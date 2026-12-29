using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.GitHub;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class SafeEditingTools
{
    private const string Prefix = "project-intelligence/test/";
    private const string Marker = ".project-intelligence/test-branch.json";
    private static readonly ConcurrentDictionary<string, Edit> Pending = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".csproj", ".props", ".targets", ".sln", ".json", ".md", ".yml", ".yaml", ".xml", ".gd", ".ts", ".js" };

    [McpServerTool, Description("Creates a uniquely named Project Intelligence test branch through the GitHub API. Does not use local Git.")]
    public static async Task<string> CreateTestBranch(string repository, string baseBranch, CancellationToken cancellationToken = default)
    {
        var client = new GitHubRepositoryClient();
        var (workflow, _) = await client.ReadFileAsync(repository, baseBranch, ".github/workflows/dotnet.yml", cancellationToken);
        if (!workflow.Contains("project-intelligence/test/**", StringComparison.Ordinal))
            throw new InvalidOperationException("The selected base branch does not include the Project Intelligence test-branch CI trigger. Use a base branch with the updated .NET workflow.");
        try
        {
            await client.ReadFileAsync(repository, baseBranch, Marker, cancellationToken);
            throw new InvalidOperationException("The reserved Project Intelligence test-branch marker already exists on the selected base branch.");
        }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // The reserved marker path is free on this base branch.
        }

        var branch = $"{Prefix}{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";
        await client.CreateBranchAsync(repository, branch, baseBranch, cancellationToken);
        var marker = JsonSerializer.Serialize(new {
            schemaVersion = 1, managedBy = "ProjectIntelligence", repository, branch, baseBranch,
            createdAt = DateTimeOffset.UtcNow,
            ownershipId = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant()
        }, Json);
        try { await client.CreateFileAsync(repository, branch, Marker, marker, "chore: register Project Intelligence test branch", cancellationToken); }
        catch { throw new InvalidOperationException($"Branch '{branch}' was created but its ownership marker failed. It was deliberately not deleted."); }
        return JsonSerializer.Serialize(new { repository, branch, baseBranch, status = "created" }, Json);
    }

    [McpServerTool, Description("Reads a text source file from a GitHub branch.")]
    public static async Task<string> ReadRepositoryFile(string repository, string branch, string path, CancellationToken cancellationToken = default)
    {
        ValidateBranch(branch); ValidatePath(path);
        var (content, sha) = await new GitHubRepositoryClient().ReadFileAsync(repository, branch, path, cancellationToken);
        return JsonSerializer.Serialize(new { repository, branch, path, sha, content }, Json);
    }

    [McpServerTool, Description("Stages a source edit on a managed test branch. Does not modify GitHub; returns a preview and staging ID.")]
    public static async Task<string> StageFileEdit(string repository, string branch, string path, string proposedContent, CancellationToken cancellationToken = default)
    {
        ValidateBranch(branch); ValidatePath(path);
        if (proposedContent.Length > 500_000) throw new ArgumentException("Proposed content exceeds 500 KB.");
        var client = new GitHubRepositoryClient();
        await VerifyOwned(client, repository, branch, cancellationToken);
        var (original, sha) = await client.ReadFileAsync(repository, branch, path, cancellationToken);
        var id = Guid.NewGuid().ToString("N");
        Pending[id] = new Edit(repository, branch, path, sha, proposedContent);
        return JsonSerializer.Serialize(new {
            stagingId = id, repository, branch, path, baseBlobSha = sha,
            changed = original != proposedContent, before = Preview(original), after = Preview(proposedContent),
            requiresApproval = true, message = "No GitHub change has been made."
        }, Json);
    }

    [McpServerTool, Description("Applies a staged edit only after explicit approval=true. Checks the original blob SHA before writing.")]
    public static async Task<string> ApplyStagedEdit(string stagingId, bool approval, CancellationToken cancellationToken = default)
    {
        if (!approval) throw new UnauthorizedAccessException("Explicit approval is required.");
        if (!Pending.TryGetValue(stagingId, out var edit)) throw new KeyNotFoundException("Staged edit not found.");
        var client = new GitHubRepositoryClient();
        await VerifyOwned(client, edit.Repository, edit.Branch, cancellationToken);
        var (_, currentSha) = await client.ReadFileAsync(edit.Repository, edit.Branch, edit.Path, cancellationToken);
        if (currentSha != edit.BlobSha) throw new InvalidOperationException("File changed after staging. Restage before applying.");
        var commit = await client.WriteFileAsync(edit.Repository, edit.Branch, edit.Path, edit.Content,
            edit.BlobSha, $"fix: update {edit.Path} via Project Intelligence", cancellationToken);
        Pending.TryRemove(stagingId, out _);
        return JsonSerializer.Serialize(new { applied = true, edit.Repository, edit.Branch, edit.Path, commit }, Json);
    }

    [McpServerTool, Description("Discards a staged edit without changing GitHub.")]
    public static string DiscardStagedEdit(string stagingId) =>
        JsonSerializer.Serialize(new { stagingId, discarded = Pending.TryRemove(stagingId, out _) }, Json);

    [McpServerTool, Description("Deletes only a marker-verified Project Intelligence test branch. Requires explicit approval and refuses branches with open pull requests.")]
    public static async Task<string> DeleteTestBranch(string repository, string branch, bool approval, CancellationToken cancellationToken = default)
    {
        ValidateBranch(branch);
        if (!approval) throw new UnauthorizedAccessException("Explicit approval is required to delete a test branch.");
        var client = new GitHubRepositoryClient();
        await VerifyOwned(client, repository, branch, cancellationToken);
        if (await client.HasOpenPullRequestAsync(repository, branch, cancellationToken))
            throw new InvalidOperationException("Branch has an open pull request; deletion refused.");
        await client.DeleteBranchAsync(repository, branch, cancellationToken);
        return JsonSerializer.Serialize(new { repository, branch, deleted = true }, Json);
    }

    private static async Task VerifyOwned(GitHubRepositoryClient client, string repository, string branch, CancellationToken ct)
    {
        var (content, _) = await client.ReadFileAsync(repository, branch, Marker, ct);
        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            root.GetProperty("managedBy").GetString() != "ProjectIntelligence" ||
            root.GetProperty("repository").GetString() != repository ||
            root.GetProperty("branch").GetString() != branch ||
            string.IsNullOrWhiteSpace(root.GetProperty("ownershipId").GetString()))
            throw new UnauthorizedAccessException("Test-branch ownership verification failed.");
    }

    private static void ValidateBranch(string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || !branch.StartsWith(Prefix, StringComparison.Ordinal) ||
            branch.Contains("..", StringComparison.Ordinal) || branch.EndsWith('/') || branch.Contains('\\'))
            throw new UnauthorizedAccessException($"Only '{Prefix}' branches are permitted.");
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Split('/').Any(x => x is "" or "." or "..") ||
            path.StartsWith(".github/", StringComparison.OrdinalIgnoreCase) || path.Equals(Marker, StringComparison.OrdinalIgnoreCase) ||
            !Extensions.Contains(Path.GetExtension(path)))
            throw new UnauthorizedAccessException("Path is not in the safe-edit allowlist.");
    }

    private static string Preview(string value) => value.Length <= 5000 ? value : value[..5000] + "\n[truncated]";
    private sealed record Edit(string Repository, string Branch, string Path, string BlobSha, string Content);
}
