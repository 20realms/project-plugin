using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.Workspace;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class BuildTools
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(15);
    private const int MaximumOutputCharacters = 30000;

    [McpServerTool, Description(
        "Runs the Project Intelligence repository's own .NET test suite using a fixed 'dotnet test' command. " +
        "Build output, NuGet packages, CLI state, and test results are isolated in one uniquely owned temporary folder. " +
        "That exact folder is automatically deleted after the run, including failed or timed-out runs. " +
        "This tool cannot build arbitrary user projects or execute arbitrary commands.")]
    public static async Task<string> RunSelfTests(CancellationToken cancellationToken = default)
    {
        var repositoryRoot = FindRepositoryRoot();
        var solutionPath = Path.Combine(repositoryRoot, "ProjectIntelligence.sln");
        if (!File.Exists(solutionPath))
        {
            throw new FileNotFoundException("The Project Intelligence solution was not found.", solutionPath);
        }

        var workspace = DisposableBuildWorkspace.Create();
        var startedAt = DateTimeOffset.UtcNow;
        string standardOutput = string.Empty;
        string standardError = string.Empty;
        int? exitCode = null;
        string? executionError = null;
        var timedOut = false;
        var cleanupSucceeded = false;

        try
        {
            Directory.CreateDirectory(workspace.ArtifactsPath);
            Directory.CreateDirectory(workspace.NuGetPackagesPath);
            Directory.CreateDirectory(workspace.DotNetHomePath);
            Directory.CreateDirectory(workspace.TestResultsPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = repositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add("test");
            startInfo.ArgumentList.Add(solutionPath);
            startInfo.ArgumentList.Add("--configuration");
            startInfo.ArgumentList.Add("Release");
            startInfo.ArgumentList.Add("--verbosity");
            startInfo.ArgumentList.Add("minimal");
            startInfo.ArgumentList.Add("--artifacts-path");
            startInfo.ArgumentList.Add(workspace.ArtifactsPath);
            startInfo.ArgumentList.Add("--results-directory");
            startInfo.ArgumentList.Add(workspace.TestResultsPath);
            startInfo.ArgumentList.Add("--logger");
            startInfo.ArgumentList.Add("trx;LogFileName=project-intelligence-tests.trx");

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

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(BuildTimeout);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
                exitCode = process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                timedOut = !cancellationToken.IsCancellationRequested;
                try
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    // The process already exited.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    executionError = "The build process could not be terminated safely; its owned temporary folder was retained.";
                    return JsonSerializer.Serialize(new
                    {
                        project = "Project Intelligence", repository = repositoryRoot, exitCode = (int?)null,
                        passed = false, timedOut, cancelled = cancellationToken.IsCancellationRequested,
                        output = string.Empty, errorOutput = string.Empty, executionError,
                        temporaryWorkspaceDeleted = false,
                        cleanupWarning = "The build process may still be running. Its isolated workspace was deliberately not deleted.",
                        testResultsRetained = false
                    }, JsonOptions);
                }
            }

            standardOutput = await ReadOutputSafely(stdoutTask);
            standardError = await ReadOutputSafely(stderrTask);

            if (cancellationToken.IsCancellationRequested)
            {
                executionError = "The build/test run was cancelled.";
            }
            else if (timedOut)
            {
                executionError = $"The build/test run exceeded the {BuildTimeout.TotalMinutes:0}-minute timeout.";
            }
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            executionError = $"The .NET CLI could not be started. Install the .NET 10 SDK and ensure 'dotnet' is on PATH. Details: {exception.Message}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            executionError = exception.Message;
        }
        finally
        {
            cleanupSucceeded = workspace.TryCleanup();
        }

        var result = new
        {
            project = "Project Intelligence",
            repository = repositoryRoot,
            command = "dotnet test ProjectIntelligence.sln --configuration Release --verbosity minimal --artifacts-path <temporary-session>/artifacts --results-directory <temporary-session>/test-results",
            startedAt,
            durationSeconds = (DateTimeOffset.UtcNow - startedAt).TotalSeconds,
            exitCode,
            passed = exitCode == 0 && executionError is null,
            timedOut,
            cancelled = cancellationToken.IsCancellationRequested,
            output = Truncate(standardOutput),
            errorOutput = Truncate(standardError),
            executionError,
            temporaryWorkspaceDeleted = cleanupSucceeded,
            cleanupWarning = cleanupSucceeded ? null : "The owned temporary build folder could not be safely deleted. No other folder was targeted. Manual cleanup may be required.",
            testResultsRetained = false
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    private static string FindRepositoryRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("PROJECT_INTELLIGENCE_SELF_REPOSITORY");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            var configured = Path.GetFullPath(configuredRoot);
            ValidateRepositoryRoot(configured);
            return configured;
        }

        var candidates = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory
        };

        foreach (var candidate in candidates)
        {
            var current = new DirectoryInfo(Path.GetFullPath(candidate));
            while (current is not null)
            {
                if (HasExpectedProjectFiles(current.FullName))
                {
                    return current.FullName;
                }

                current = current.Parent;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the Project Intelligence repository. Set PROJECT_INTELLIGENCE_SELF_REPOSITORY to its root directory.");
    }

    private static void ValidateRepositoryRoot(string root)
    {
        if (!HasExpectedProjectFiles(root))
        {
            throw new InvalidOperationException(
                "PROJECT_INTELLIGENCE_SELF_REPOSITORY must point to the Project Intelligence repository root.");
        }
    }

    private static bool HasExpectedProjectFiles(string root) =>
        File.Exists(Path.Combine(root, "ProjectIntelligence.sln")) &&
        File.Exists(Path.Combine(root, "src", "ProjectIntelligence.Server", "ProjectIntelligence.Server.csproj"));

    private static async Task<string> ReadOutputSafely(Task<string> outputTask)
    {
        try
        {
            return await outputTask;
        }
        catch (OperationCanceledException)
        {
            return "[Output capture was cancelled.]";
        }
        catch (IOException exception)
        {
            return $"[Output capture failed: {exception.Message}]";
        }
    }

    private static string Truncate(string value) =>
        value.Length <= MaximumOutputCharacters
            ? value
            : value[..MaximumOutputCharacters] + Environment.NewLine + "[Output truncated.]";
}
