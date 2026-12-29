using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ProjectIntelligence.Server.GitHub;

public sealed class GitHubRepositoryClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public GitHubRepositoryClient(HttpClient? httpClient = null)
    {
        var token = Environment.GetEnvironmentVariable("PROJECT_INTELLIGENCE_GITHUB_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("GitHub repository editing is not configured. Set PROJECT_INTELLIGENCE_GITHUB_TOKEN to a fine-grained token with Contents read/write permission, then restart Project Intelligence.");

        _http = httpClient ?? new HttpClient();
        _http.BaseAddress ??= new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ProjectIntelligence/0.2");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<string> GetBranchHeadAsync(string repository, string branch, CancellationToken ct)
    {
        using var response = await _http.GetAsync($"repos/{ValidateRepository(repository)}/branches/{EscapePath(branch)}", ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.GetProperty("commit").GetProperty("sha").GetString()
            ?? throw new InvalidOperationException("GitHub returned a branch without a commit SHA.");
    }

    public async Task CreateBranchAsync(string repository, string branch, string baseBranch, CancellationToken ct)
    {
        var baseSha = await GetBranchHeadAsync(repository, baseBranch, ct);
        using var response = await _http.PostAsJsonAsync($"repos/{ValidateRepository(repository)}/git/refs",
            new { @ref = $"refs/heads/{branch}", sha = baseSha }, JsonOptions, ct);
        await EnsureSuccess(response, ct);
    }

    public async Task DeleteBranchAsync(string repository, string branch, CancellationToken ct)
    {
        using var response = await _http.DeleteAsync(
            $"repos/{ValidateRepository(repository)}/git/refs/heads/{EscapePath(branch)}", ct);
        await EnsureSuccess(response, ct);
    }

    public async Task<(string Content, string Sha)> ReadFileAsync(
        string repository, string branch, string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"repos/{ValidateRepository(repository)}/contents/{EscapePath(path)}?ref={Uri.EscapeDataString(branch)}", ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        if (root.GetProperty("type").GetString() != "file")
            throw new InvalidOperationException("The requested GitHub path is not a file.");
        var encoded = root.GetProperty("content").GetString()
            ?? throw new InvalidOperationException("GitHub returned no file content.");
        return (new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded.Replace("\n", ""))),
            root.GetProperty("sha").GetString()!);
    }

    public async Task<string> CreateFileAsync(
        string repository, string branch, string path, string content, string message, CancellationToken ct)
    {
        using var response = await _http.PutAsJsonAsync(
            $"repos/{ValidateRepository(repository)}/contents/{EscapePath(path)}",
            new { message, content = Convert.ToBase64String(Encoding.UTF8.GetBytes(content)), branch }, JsonOptions, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.GetProperty("commit").GetProperty("sha").GetString()!;
    }

    public async Task<string> WriteFileAsync(
        string repository, string branch, string path, string content, string expectedSha,
        string commitMessage, CancellationToken ct)
    {
        using var response = await _http.PutAsJsonAsync(
            $"repos/{ValidateRepository(repository)}/contents/{EscapePath(path)}",
            new { message = commitMessage, content = Convert.ToBase64String(Encoding.UTF8.GetBytes(content)), sha = expectedSha, branch },
            JsonOptions, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.GetProperty("commit").GetProperty("sha").GetString()!;
    }

    public async Task DownloadBranchArchiveAsync(string repository, string branch, string destinationPath, CancellationToken ct)
    {
        var url = $"repos/{ValidateRepository(repository)}/zipball/{Uri.EscapeDataString(branch)}";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccess(response, ct);
        const long maximumArchiveBytes = 100L * 1024 * 1024;
        if (response.Content.Headers.ContentLength is > maximumArchiveBytes)
            throw new InvalidOperationException("GitHub source archive exceeds the 100 MB download limit.");
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await source.CopyToAsync(destination, ct);
        if (destination.Length > maximumArchiveBytes)
            throw new InvalidOperationException("GitHub source archive exceeded the 100 MB download limit.");
    }

    public async Task<bool> HasOpenPullRequestAsync(string repository, string branch, CancellationToken ct)
    {
        var owner = repository.Split('/')[0];
        var query = $"repos/{ValidateRepository(repository)}/pulls?state=open&head={Uri.EscapeDataString(owner + ":" + branch)}&per_page=1";
        using var response = await _http.GetAsync(query, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.GetArrayLength() > 0;
    }

    private static string ValidateRepository(string repository)
    {
        var parts = repository.Split('/');
        if (parts.Length != 2 || parts.Any(p => string.IsNullOrWhiteSpace(p) ||
            p.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '.' or '_'))))
            throw new ArgumentException("Repository must use owner/name format.", nameof(repository));
        return repository;
    }

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        var detail = body.Length > 1200 ? body[..1200] : body;
        throw new HttpRequestException($"GitHub API returned {(int)response.StatusCode} ({response.StatusCode}): {detail}",
            null, response.StatusCode);
    }
}
