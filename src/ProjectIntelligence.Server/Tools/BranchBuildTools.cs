using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.GitHub;
using ProjectIntelligence.Server.Workspace;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class BranchBuildTools
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private const string MarkerPath = ".project-intelligence/test-branch.json";

    [McpServerTool, Description("Downloads a marker-verified Project Intelligence test branch through GitHub, extracts it into the owned temporary workspace, and runs its .NET tests. No local Git executable is used.")]
    public static async Task<string> RunBranchTests(string repository, string branch, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(branch) || !branch.StartsWith("project-intelligence/test/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Only Project Intelligence test branches can be built.");
        var client = new GitHubRepositoryClient();
        var (markerText, _) = await client.ReadFileAsync(repository, branch, MarkerPath, cancellationToken);
        using (var marker = JsonDocument.Parse(markerText))
        {
            var root = marker.RootElement;
            if (root.GetProperty("managedBy").GetString() != "ProjectIntelligence" ||
                root.GetProperty("repository").GetString() != repository ||
                root.GetProperty("branch").GetString() != branch ||
                string.IsNullOrWhiteSpace(root.GetProperty("ownershipId").GetString()))
                throw new UnauthorizedAccessException("Test branch ownership could not be verified.");
        }

        var workspace = DisposableBuildWorkspace.Create();
        var started = DateTimeOffset.UtcNow;
        string output = "", error = "";
        string? executionError = null;
        int? exitCode = null;
        bool timedOut = false, processMayStillRun = false, deleted = false;
        try
        {
            Directory.CreateDirectory(workspace.SourcePath);
            Directory.CreateDirectory(workspace.ArtifactsPath);
            Directory.CreateDirectory(workspace.NuGetPackagesPath);
            Directory.CreateDirectory(workspace.DotNetHomePath);
            Directory.CreateDirectory(workspace.TestResultsPath);
            await client.DownloadBranchArchiveAsync(repository, branch, workspace.ArchivePath, cancellationToken);
            using (var archive = ZipFile.OpenRead(workspace.ArchivePath))
            {
                const long maximumExpandedBytes = 512L * 1024 * 1024;
                if (archive.Entries.Count > 20000 || archive.Entries.Sum(entry => entry.Length) > maximumExpandedBytes)
                    throw new InvalidOperationException("The GitHub source archive exceeds extraction safety limits.");
            }
            ZipFile.ExtractToDirectory(workspace.ArchivePath, workspace.SourcePath, overwriteFiles: false);
            var solutions = Directory.EnumerateFiles(workspace.SourcePath, "*.sln", SearchOption.AllDirectories).ToArray();
            if (solutions.Length != 1)
                throw new InvalidOperationException($"Expected exactly one .sln file in the branch archive; found {solutions.Length}.");

            var solution = solutions[0];
            var startInfo = new ProcessStartInfo {
                FileName = "dotnet", WorkingDirectory = Path.GetDirectoryName(solution)!,
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
            };
            foreach (var arg in new[] { "test", solution, "--configuration", "Release", "--verbosity", "minimal",
                         "--artifacts-path", workspace.ArtifactsPath, "--results-directory", workspace.TestResultsPath,
                         "--logger", "trx;LogFileName=branch-tests.trx" }) startInfo.ArgumentList.Add(arg);
            startInfo.Environment["NUGET_PACKAGES"] = workspace.NuGetPackagesPath;
            startInfo.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Combine(workspace.DirectoryPath, "nuget-http-cache");
            startInfo.Environment["NUGET_SCRATCH"] = Path.Combine(workspace.DirectoryPath, "nuget-scratch");
            startInfo.Environment["DOTNET_CLI_HOME"] = workspace.DotNetHomePath;
            startInfo.Environment["DOTNET_NOLOGO"] = "1";
            startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
            startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try { await process.WaitForExitAsync(timeout.Token); exitCode = process.ExitCode; }
            catch (OperationCanceledException)
            {
                timedOut = !cancellationToken.IsCancellationRequested;
                try { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception)
                { processMayStillRun = true; executionError = "Could not terminate build process safely; workspace retained."; }
            }
            if (!processMayStillRun) { output = await SafeRead(stdout); error = await SafeRead(stderr); }
            if (timedOut && executionError is null) executionError = "Branch tests exceeded 15 minutes.";
            if (cancellationToken.IsCancellationRequested && executionError is null) executionError = "Branch test run cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        { executionError = ex.Message; }
        finally { deleted = !processMayStillRun && workspace.TryCleanup(); }

        return JsonSerializer.Serialize(new {
            repository, branch, exitCode, passed = exitCode == 0 && executionError is null,
            timedOut, cancelled = cancellationToken.IsCancellationRequested,
            durationSeconds = (DateTimeOffset.UtcNow - started).TotalSeconds,
            output = Truncate(output), errorOutput = Truncate(error), executionError,
            diagnostics = ProjectIntelligence.Server.Diagnostics.DotNetDiagnosticParser.Parse(output + Environment.NewLine + error),
            temporaryWorkspaceDeleted = deleted,
            cleanupWarning = deleted ? null : "The owned build workspace could not be safely deleted or the process may still be running."
        }, Json);
    }

    private static async Task<string> SafeRead(Task<string> task)
    {
        try { return await task; }
        catch (OperationCanceledException) { return "[Output capture cancelled.]"; }
        catch (IOException ex) { return $"[Output capture failed: {ex.Message}]"; }
    }
    private static string Truncate(string value) => value.Length <= 30000 ? value : value[..30000] + Environment.NewLine + "[Output truncated.]";
}
