using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.GitHub;
using ProjectIntelligence.Server.Diagnostics;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class BranchBuildTools
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
    private const string MarkerPath = ".project-intelligence/test-branch.json";

    [McpServerTool, Description(
        "Runs the .NET build/test workflow for a marker-verified Project Intelligence test branch on an isolated GitHub Actions runner. " +
        "Polls the workflow, retrieves its logs, and returns structured compiler diagnostics. No repository code is executed on the developer's machine.")]
    public static async Task<string> RunBranchTests(
        [Description("GitHub repository in owner/name format.")] string repository,
        [Description("Project Intelligence test branch created by create_test_branch.")] string branch,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch) || !branch.StartsWith("project-intelligence/test/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Only Project Intelligence test branches can be built.");

        var client = new GitHubRepositoryClient();
        var (markerText, _) = await client.ReadFileAsync(repository, branch, MarkerPath, cancellationToken);
        using (var marker = JsonDocument.Parse(markerText))
        {
            var root = marker.RootElement;
            if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
                root.GetProperty("managedBy").GetString() != "ProjectIntelligence" ||
                root.GetProperty("repository").GetString() != repository ||
                root.GetProperty("branch").GetString() != branch ||
                string.IsNullOrWhiteSpace(root.GetProperty("ownershipId").GetString()))
                throw new UnauthorizedAccessException("Test branch ownership could not be verified.");
        }

        var headSha = await client.GetBranchHeadAsync(repository, branch, cancellationToken);
        await client.DispatchWorkflowAsync(repository, branch, cancellationToken);
        var started = DateTimeOffset.UtcNow;
        (long Id, string Status, string? Conclusion, string Url)? run = null;

        while (DateTimeOffset.UtcNow - started < Timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            run = await client.FindWorkflowRunAsync(repository, branch, headSha, cancellationToken);
            if (run is not null && run.Value.Status == "completed") break;
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }

        if (run is null)
            throw new TimeoutException("GitHub Actions did not register the dispatched test run before the 15-minute deadline.");
        if (run.Value.Status != "completed")
            throw new TimeoutException($"GitHub Actions run {run.Value.Id} did not complete within 15 minutes. See {run.Value.Url}");

        var archiveBytes = await client.DownloadWorkflowLogsAsync(repository, run.Value.Id, cancellationToken);
        var logText = ReadLogs(archiveBytes);
        var diagnostics = DotNetDiagnosticParser.Parse(logText);
        return JsonSerializer.Serialize(new
        {
            repository, branch, headSha,
            workflowRunId = run.Value.Id,
            workflowUrl = run.Value.Url,
            status = run.Value.Status,
            conclusion = run.Value.Conclusion,
            passed = run.Value.Conclusion == "success",
            durationSeconds = (DateTimeOffset.UtcNow - started).TotalSeconds,
            diagnostics,
            diagnosticCount = diagnostics.Count,
            output = logText.Length <= 30000 ? logText : logText[..30000] + Environment.NewLine + "[Logs truncated.]",
            executionEnvironment = "GitHub Actions isolated runner",
            localSourceExecution = false,
            temporaryBuildWorkspace = "GitHub Actions runner temp directory; cleanup runs even after failure."
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string ReadLogs(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes);
        using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
        if (archive.Entries.Count > 100)
            throw new InvalidOperationException("Workflow log archive contains too many entries.");
        var builder = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > 5 * 1024 * 1024) continue;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            builder.AppendLine(reader.ReadToEnd());
            if (builder.Length >= 100_000) break;
        }
        return builder.ToString();
    }
}
