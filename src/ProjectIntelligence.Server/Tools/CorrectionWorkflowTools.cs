using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.GitHub;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class CorrectionWorkflowTools
{
    private const string Prefix = "project-intelligence/test/";
    private const string SessionPath = ".project-intelligence/correction-session.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".csproj", ".props", ".targets", ".sln", ".json", ".md", ".yml", ".yaml", ".xml", ".gd", ".ts", ".js" };

    [McpServerTool, Description(
        "Applies one bounded, explicitly approved batch of AI-proposed corrections to a managed test branch, then runs GitHub Actions tests. " +
        "Returns diagnostics for the next reasoning pass. The branch allows at most three correction iterations; this tool does not invent patches itself.")]
    public static async Task<string> RunCorrectionIteration(
        [Description("Repository in owner/name format.")] string repository,
        [Description("Managed test branch.")] string branch,
        [Description("JSON array of { path, content } complete-file proposals generated from the latest diagnostics.")] string changesJson,
        [Description("Must be true to authorize applying this batch to the isolated test branch.")] bool approval,
        CancellationToken cancellationToken = default)
    {
        ValidateManagedBranch(branch);
        if (!approval) throw new UnauthorizedAccessException("Explicit approval is required before applying correction proposals.");

        using var changes = JsonDocument.Parse(changesJson);
        if (changes.RootElement.ValueKind != JsonValueKind.Array || changes.RootElement.GetArrayLength() is < 1 or > 10)
            throw new ArgumentException("Provide between 1 and 10 file changes.");
        var client = new GitHubRepositoryClient();
        await VerifyManagedBranch(client, repository, branch, cancellationToken);
        var session = await ReadSession(client, repository, branch, cancellationToken);
        if (session.Attempts >= 3)
            throw new InvalidOperationException("The correction session reached its three-iteration limit. Start a new test branch for another attempt.");

        var changedPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in changes.RootElement.EnumerateArray())
        {
            var path = item.GetProperty("path").GetString() ?? throw new ArgumentException("Every change needs a path.");
            var proposed = item.GetProperty("content").GetString() ?? throw new ArgumentException("Every change needs string content.");
            ValidatePath(path);
            if (!changedPaths.Add(path)) throw new ArgumentException($"Duplicate path in correction batch: {path}");
            if (proposed.Length > 500_000) throw new ArgumentException($"Proposed file exceeds 500 KB: {path}");
        }

        // Apply sequentially so every write has its own fresh blob-SHA concurrency check.
        foreach (var item in changes.RootElement.EnumerateArray())
        {
            var path = item.GetProperty("path").GetString()!;
            var proposed = item.GetProperty("content").GetString()!;
            var staged = await SafeEditingTools.StageFileEdit(repository, branch, path, proposed, cancellationToken);
            using var stageResult = JsonDocument.Parse(staged);
            var stagingId = stageResult.RootElement.GetProperty("stagingId").GetString()!;
            await SafeEditingTools.ApplyStagedEdit(stagingId, true, cancellationToken);
        }

        var testJson = await BranchBuildTools.RunBranchTests(repository, branch, cancellationToken);
        using var test = JsonDocument.Parse(testJson);
        var root = test.RootElement;
        var passed = root.GetProperty("passed").GetBoolean();
        var next = session with
        {
            Attempts = session.Attempts + 1,
            History = session.History.Append(new Iteration(
                session.Attempts + 1, DateTimeOffset.UtcNow, changedPaths.ToArray(), passed,
                root.TryGetProperty("workflowUrl", out var url) ? url.GetString() : null,
                root.TryGetProperty("diagnosticCount", out var count) ? count.GetInt32() : 0)).ToArray()
        };
        await WriteSession(client, repository, branch, next, cancellationToken);

        return JsonSerializer.Serialize(new
        {
            repository, branch, iteration = next.Attempts, maximumIterations = 3,
            passed, headSha = root.GetProperty("headSha").GetString(),
            workflowUrl = root.GetProperty("workflowUrl").GetString(),
            diagnostics = root.GetProperty("diagnostics"),
            remainingIterations = 3 - next.Attempts,
            nextAction = passed ? "Review the successful correction and prepare clean promotion." :
                next.Attempts < 3 ? "Use the returned diagnostics to prepare a revised proposal, then call run_correction_iteration again." :
                "Iteration limit reached. Inspect the branch manually or start a new test session."
        }, Json);
    }

    [McpServerTool, Description(
        "Reconstructs a clean promotion branch from the selected base branch by copying only explicitly selected complete files " +
        "from a tested managed branch. Re-runs GitHub Actions on the clean branch and creates a draft PR only if it passes. " +
        "Never merges to dev or main. Whole-file copying cannot separate unrelated edits inside the same file; select only files whose complete contents are safe to promote.")]
    public static async Task<string> PromoteVerifiedCorrection(
        [Description("Repository in owner/name format.")] string repository,
        [Description("Managed source test branch that passed its latest correction iteration.")] string sourceBranch,
        [Description("Exact source headSha returned by the successful test run; prevents promoting a branch that changed afterward.")] string expectedSourceHeadSha,
        [Description("Clean target base branch, normally dev or main.")] string baseBranch,
        [Description("JSON array of complete file paths to promote, including all required dependency files. No globs.")] string selectedPathsJson,
        [Description("Short correction summary used in the draft pull request.")] string summary,
        CancellationToken cancellationToken = default)
    {
        ValidateManagedBranch(sourceBranch);
        if (string.IsNullOrWhiteSpace(expectedSourceHeadSha) || string.IsNullOrWhiteSpace(baseBranch) ||
            string.IsNullOrWhiteSpace(summary) || summary.Length > 200)
            throw new ArgumentException("Expected source SHA, base branch, and a summary of at most 200 characters are required.");

        using var selection = JsonDocument.Parse(selectedPathsJson);
        if (selection.RootElement.ValueKind != JsonValueKind.Array || selection.RootElement.GetArrayLength() is < 1 or > 20)
            throw new ArgumentException("Select between 1 and 20 complete files for promotion.");
        var paths = selection.RootElement.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        foreach (var path in paths) ValidatePath(path);
        if (paths.Distinct(StringComparer.Ordinal).Count() != paths.Length)
            throw new ArgumentException("Promotion file list contains duplicate paths.");

        var client = new GitHubRepositoryClient();
        await VerifyManagedBranch(client, repository, sourceBranch, cancellationToken);
        var actualSourceHead = await client.GetBranchHeadAsync(repository, sourceBranch, cancellationToken);
        if (!string.Equals(actualSourceHead, expectedSourceHeadSha, StringComparison.Ordinal))
            throw new InvalidOperationException("Source branch changed after its successful test. Re-test it and use the new head SHA.");

        // Build from the clean target, not from the experimental branch. The test-branch marker is created separately.
        var created = await SafeEditingTools.CreateTestBranch(repository, baseBranch, cancellationToken);
        using var createdResult = JsonDocument.Parse(created);
        var promotionBranch = createdResult.RootElement.GetProperty("branch").GetString()!;
        foreach (var path in paths)
            await client.CopyFileFromBranchAsync(repository, sourceBranch, promotionBranch, path, cancellationToken);

        var testJson = await BranchBuildTools.RunBranchTests(repository, promotionBranch, cancellationToken);
        using var test = JsonDocument.Parse(testJson);
        var passed = test.RootElement.GetProperty("passed").GetBoolean();
        if (!passed)
        {
            return JsonSerializer.Serialize(new
            {
                promoted = false, repository, sourceBranch, promotionBranch, baseBranch,
                selectedPaths = paths, passed = false,
                workflowUrl = test.RootElement.GetProperty("workflowUrl").GetString(),
                diagnostics = test.RootElement.GetProperty("diagnostics"),
                message = "Clean-branch verification failed. No pull request was created; the isolated promotion branch is retained for inspection."
            }, Json);
        }

        var pullRequestUrl = await client.CreatePullRequestAsync(repository, promotionBranch, baseBranch,
            $"fix: {summary}", BuildPullRequestBody(sourceBranch, expectedSourceHeadSha, paths,
                test.RootElement.GetProperty("workflowUrl").GetString()), cancellationToken);

        return JsonSerializer.Serialize(new
        {
            promoted = true, repository, sourceBranch, promotionBranch, baseBranch,
            selectedPaths = paths, passed = true, pullRequestUrl,
            workflowUrl = test.RootElement.GetProperty("workflowUrl").GetString(),
            mergeRequiresHumanApproval = true,
            message = "Only the selected complete files were reconstructed on a clean base and independently passed CI. A draft pull request is ready for review; no branch was merged."
        }, Json);
    }

    private static string BuildPullRequestBody(string sourceBranch, string sourceSha, string[] paths, string? workflowUrl) =>
        $"""
        ## Verified correction

        Reconstructed from `{sourceBranch}` at `{sourceSha}` onto a clean base branch.

        ### Promoted files
        {string.Join(Environment.NewLine, paths.Select(p => "- `" + p + "`"))}

        ### Verification
        - Clean promotion branch passed the repository GitHub Actions workflow.
        - Workflow: {workflowUrl}

        ### Safety
        - Experimental branch history and unselected files were not merged.
        - Files are copied as complete files. Review for unrelated edits within selected files.
        - This is a draft pull request. Human review and merge are required.
        """;

    private static async Task<Session> ReadSession(GitHubRepositoryClient client, string repository, string branch, CancellationToken ct)
    {
        try
        {
            var (content, _) = await client.ReadFileAsync(repository, branch, SessionPath, ct);
            return JsonSerializer.Deserialize<Session>(content, Json) ?? new Session(0, []);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new Session(0, []);
        }
    }

    private static async Task WriteSession(GitHubRepositoryClient client, string repository, string branch, Session session, CancellationToken ct)
    {
        var content = JsonSerializer.Serialize(session, Json);
        try
        {
            var (_, sha) = await client.ReadFileAsync(repository, branch, SessionPath, ct);
            await client.WriteFileAsync(repository, branch, SessionPath, content, sha, "chore: record correction iteration", ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await client.CreateFileAsync(repository, branch, SessionPath, content, "chore: initialize correction session", ct);
        }
    }

    private static async Task VerifyManagedBranch(GitHubRepositoryClient client, string repository, string branch, CancellationToken ct)
    {
        var (content, _) = await client.ReadFileAsync(repository, branch, ".project-intelligence/test-branch.json", ct);
        using var marker = JsonDocument.Parse(content);
        var root = marker.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            root.GetProperty("managedBy").GetString() != "ProjectIntelligence" ||
            root.GetProperty("repository").GetString() != repository ||
            root.GetProperty("branch").GetString() != branch ||
            string.IsNullOrWhiteSpace(root.GetProperty("ownershipId").GetString()))
            throw new UnauthorizedAccessException("Test-branch ownership verification failed.");
    }

    private static void ValidateManagedBranch(string branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || !branch.StartsWith(Prefix, StringComparison.Ordinal) ||
            branch.Contains("..", StringComparison.Ordinal) || branch.EndsWith('/') || branch.Contains('\\'))
            throw new UnauthorizedAccessException($"Only '{Prefix}' branches are permitted.");
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Split('/').Any(x => x is "" or "." or "..") ||
            path.StartsWith(".github/", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(".project-intelligence/", StringComparison.OrdinalIgnoreCase) ||
            !AllowedExtensions.Contains(Path.GetExtension(path)))
            throw new UnauthorizedAccessException($"Promotion path is not permitted: {path}");
    }

    private sealed record Session(int Attempts, Iteration[] History);
    private sealed record Iteration(int Number, DateTimeOffset At, string[] Paths, bool Passed, string? WorkflowUrl, int DiagnosticCount);
}
