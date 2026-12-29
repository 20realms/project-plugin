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

    public async Task<(long Id, string Status, string? Conclusion, string Url)?> FindWorkflowRunAsync(
        string repository, string branch, string expectedHeadSha, CancellationToken ct)
    {
        var query = $"repos/{ValidateRepository(repository)}/actions/workflows/dotnet.yml/runs?branch={Uri.EscapeDataString(branch)}&event=push&per_page=20";
        using var response = await _http.GetAsync(query, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        foreach (var run in document.RootElement.GetProperty("workflow_runs").EnumerateArray())
        {
            if (run.GetProperty("head_sha").GetString() != expectedHeadSha) continue;
            return (
                run.GetProperty("id").GetInt64(),
                run.GetProperty("status").GetString() ?? "unknown",
                run.TryGetProperty("conclusion", out var conclusion) && conclusion.ValueKind != JsonValueKind.Null
                    ? conclusion.GetString() : null,
                run.GetProperty("html_url").GetString() ?? string.Empty);
        }
        return null;
    }

    public async Task<byte[]> DownloadWorkflowLogsAsync(string repository, long runId, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"repos/{ValidateRepository(repository)}/actions/runs/{runId}/logs",
            HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccess(response, ct);
        const int maximumLogArchiveBytes = 100 * 1024 * 1024;
        if (response.Content.Headers.ContentLength is > maximumLogArchiveBytes)
            throw new InvalidOperationException("Workflow logs exceed the 100 MB download limit.");
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > maximumLogArchiveBytes)
            throw new InvalidOperationException("Workflow logs exceed the 100 MB download limit.");
        return bytes;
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




    public async Task<IReadOnlyList<string>> ListRepositoryPathsAsync(
        string repository, string branch, CancellationToken ct)
    {
        var head = branch.Length == 40 && branch.All(Uri.IsHexDigit)
            ? branch
            : await GetBranchHeadAsync(repository, branch, ct);
        using var commitResponse = await _http.GetAsync(
            $"repos/{ValidateRepository(repository)}/git/commits/{Uri.EscapeDataString(head)}", ct);
        await EnsureSuccess(commitResponse, ct);
        using var commitDocument = JsonDocument.Parse(await commitResponse.Content.ReadAsStringAsync(ct));
        var treeSha = commitDocument.RootElement.GetProperty("tree").GetProperty("sha").GetString()
            ?? throw new InvalidOperationException("GitHub returned a commit without a tree SHA.");
        using var response = await _http.GetAsync(
            $"repos/{ValidateRepository(repository)}/git/trees/{Uri.EscapeDataString(treeSha)}?recursive=1", ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (document.RootElement.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
            throw new InvalidOperationException("Repository tree is truncated; dependency analysis cannot guarantee a complete project graph.");
        return document.RootElement.GetProperty("tree").EnumerateArray()
            .Where(entry => entry.GetProperty("type").GetString() == "blob")
            .Select(entry => entry.GetProperty("path").GetString() ?? "")
            .Where(path => path.Length > 0).ToArray();
    }

    public async Task<(string MergeBaseSha, IReadOnlyList<(string Path, string Status)> Files)> CompareChangedFilesAsync(
        string repository, string baseBranch, string headBranch, CancellationToken ct)
    {
        var route = $"repos/{ValidateRepository(repository)}/compare/{Uri.EscapeDataString(baseBranch)}...{Uri.EscapeDataString(headBranch)}";
        using var response = await _http.GetAsync(route, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("GitHub compare response did not include a file list.");
        if (files.GetArrayLength() >= 300)
            throw new InvalidOperationException("GitHub compare reached its 300-file response limit. Split the correction into a smaller test branch.");
        var mergeBase = document.RootElement.GetProperty("merge_base_commit").GetProperty("sha").GetString()
            ?? throw new InvalidOperationException("GitHub compare response did not include its merge-base SHA.");
        var changed = files.EnumerateArray().Select(file =>
            (file.GetProperty("filename").GetString() ?? "",
             file.TryGetProperty("status", out var status) ? status.GetString() ?? "modified" : "modified")).ToArray();
        return (mergeBase, changed);
    }

    public async Task DeleteFileAsync(
        string repository, string branch, string path, string expectedSha, string message, CancellationToken ct)
    {
        using var response = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Delete,
            $"repos/{ValidateRepository(repository)}/contents/{EscapePath(path)}")
        {
            Content = JsonContent.Create(new { message, sha = expectedSha, branch }, options: JsonOptions)
        }, ct);
        await EnsureSuccess(response, ct);
    }

    public async Task<string> CreatePullRequestAsync(
        string repository, string head, string baseBranch, string title, string body, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(
            $"repos/{ValidateRepository(repository)}/pulls",
            new { title, head, @base = baseBranch, body, draft = true, maintainer_can_modify = false },
            JsonOptions, ct);
        await EnsureSuccess(response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.GetProperty("html_url").GetString()
            ?? throw new InvalidOperationException("GitHub created a pull request without a URL.");
    }

    public async Task CopyFileFromBranchAsync(
        string repository, string sourceBranch, string destinationBranch, string path, CancellationToken ct)
    {
        var (content, _) = await ReadFileAsync(repository, sourceBranch, path, ct);
        try
        {
            var (_, destinationSha) = await ReadFileAsync(repository, destinationBranch, path, ct);
            await WriteFileAsync(repository, destinationBranch, path, content, destinationSha,
                $"fix: promote verified correction in {path}", ct);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await CreateFileAsync(repository, destinationBranch, path, content,
                $"fix: promote verified correction in {path}", ct);
        }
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
