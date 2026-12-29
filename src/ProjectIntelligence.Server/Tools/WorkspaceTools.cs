using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.Workspace;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class WorkspaceTools
{
    private static readonly ProjectRegistry Registry = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int MaximumFileBytes = 1_000_000;

    [McpServerTool, Description(
        "Lists the local project directories explicitly allowlisted through PROJECT_INTELLIGENCE_ROOTS. " +
        "Call this first and use the returned absolute project path for other workspace tools.")]
    public static string ListProjects()
    {
        var projects = Registry.GetProjects();
        return JsonSerializer.Serialize(new
        {
            projects,
            configuration = projects.Count == 0
                ? "Set PROJECT_INTELLIGENCE_ROOTS to one or more project directories separated by the platform path separator, then restart the server."
                : null
        }, JsonOptions);
    }

    [McpServerTool, Description(
        "Lists files and directories immediately inside a project directory. Paths are relative to the selected project.")]
    public static string ListFiles(
        [Description("Absolute project path returned by list_projects.")] string projectPath,
        [Description("Directory relative to the project root. Use '.' for the root.")] string relativeDirectory = ".")
    {
        var root = Registry.GetProjectRoot(projectPath);
        var directory = Registry.ResolveProjectPath(root, relativeDirectory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {relativeDirectory}");
        }

        var entries = new List<object>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            var info = isDirectory ? (FileSystemInfo)new DirectoryInfo(entry) : new FileInfo(entry);
            entries.Add(new
            {
                path = ProjectRegistry.ToRelativePath(root, entry),
                type = isDirectory ? "directory" : "file",
                sizeBytes = isDirectory ? (long?)null : ((FileInfo)info).Length
            });
        }

        return JsonSerializer.Serialize(new
        {
            project = root,
            directory = ProjectRegistry.ToRelativePath(root, directory),
            entries
        }, JsonOptions);
    }

    [McpServerTool, Description(
        "Reads a UTF-8 text file from an allowlisted project. Only project-relative paths are accepted; " +
        "files larger than 1 MB and symbolic links are rejected.")]
    public static string ReadFile(
        [Description("Absolute project path returned by list_projects.")] string projectPath,
        [Description("File path relative to the project root.")] string relativePath,
        [Description("Maximum number of characters to return (1-50000).")] int maxCharacters = 20000)
    {
        if (maxCharacters is < 1 or > 50000)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters), "maxCharacters must be between 1 and 50000.");
        }

        var root = Registry.GetProjectRoot(projectPath);
        var fullPath = Registry.ResolveProjectPath(root, relativePath);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The requested project file was not found.", relativePath);
        }

        if (info.Length > MaximumFileBytes)
        {
            throw new InvalidOperationException("Files larger than 1 MB are not read by this tool.");
        }

        var content = File.ReadAllText(fullPath, Encoding.UTF8);
        var truncated = content.Length > maxCharacters;
        if (truncated)
        {
            content = content[..maxCharacters];
        }

        return JsonSerializer.Serialize(new
        {
            path = ProjectRegistry.ToRelativePath(root, fullPath),
            content,
            truncated,
            totalCharacters = info.Length
        }, JsonOptions);
    }

    [McpServerTool, Description(
        "Searches indexed text/source files in an allowlisted project. Skips build output, dependency folders, " +
        "hidden links, and files larger than 1 MB. Returns matching lines with project-relative paths.")]
    public static string SearchText(
        [Description("Absolute project path returned by list_projects.")] string projectPath,
        [Description("Text to find (case-insensitive).")] string query,
        [Description("Maximum number of matching lines to return (1-100).")] int maxResults = 50)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200)
        {
            throw new ArgumentException("Query must contain between 1 and 200 characters.", nameof(query));
        }

        if (maxResults is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maxResults), "maxResults must be between 1 and 100.");
        }

        var root = Registry.GetProjectRoot(projectPath);
        var matches = new List<object>();

        foreach (var file in Registry.EnumerateTextFiles(root))
        {
            if (matches.Count >= maxResults)
            {
                break;
            }

            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaximumFileBytes)
                {
                    continue;
                }

                var lineNumber = 0;
                foreach (var line in File.ReadLines(file))
                {
                    lineNumber++;
                    var index = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                    if (index < 0)
                    {
                        continue;
                    }

                    matches.Add(new
                    {
                        path = ProjectRegistry.ToRelativePath(root, file),
                        line = lineNumber,
                        text = line.Length > 500 ? line[..500] : line
                    });

                    if (matches.Count >= maxResults)
                    {
                        break;
                    }
                }
            }
            catch (IOException)
            {
                // A file can disappear or become unavailable while a search is running.
            }
            catch (UnauthorizedAccessException)
            {
                // Continue searching the remaining project files.
            }
        }

        return JsonSerializer.Serialize(new
        {
            project = root,
            query,
            resultCount = matches.Count,
            truncated = matches.Count >= maxResults,
            matches
        }, JsonOptions);
    }

    [McpServerTool, Description(
        "Returns Git working-tree status for an allowlisted project. Executes only the fixed, read-only command 'git status --short --branch'.")]
    public static string GetGitStatus(
        [Description("Absolute project path returned by list_projects.")] string projectPath)
    {
        var root = Registry.GetProjectRoot(projectPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("status");
        startInfo.ArgumentList.Add("--short");
        startInfo.ArgumentList.Add("--branch");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();

            return JsonSerializer.Serialize(new
            {
                project = root,
                exitCode = process.ExitCode,
                output = stdoutTask.GetAwaiter().GetResult(),
                error = stderrTask.GetAwaiter().GetResult()
            }, JsonOptions);
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException("Git could not be started. Install Git and ensure it is on PATH.", exception);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException("Git status exceeded the 10-second time limit.");
        }
    }
}
