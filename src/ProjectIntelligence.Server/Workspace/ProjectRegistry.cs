using System.Collections.Concurrent;

namespace ProjectIntelligence.Server.Workspace;

public sealed record ProjectRoot(string Name, string Path);

public sealed class ProjectRegistry
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".godot", "bin", "obj", "node_modules", "packages",
        "Library", "Temp", "dist", "build", "artifacts", ".idea"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csx", ".gd", ".ts", ".tsx", ".js", ".jsx", ".json", ".xml",
        ".yml", ".yaml", ".md", ".txt", ".toml", ".props", ".targets", ".sln",
        ".slnx", ".csproj", ".gdproj", ".shader", ".tres", ".tscn", ".cfg",
        ".ini", ".py", ".cpp", ".c", ".h", ".hpp", ".rs", ".go", ".java",
        ".html", ".css", ".sql", ".ps1", ".sh", ".bat", ".editorconfig"
    };

    public IReadOnlyList<ProjectRoot> GetProjects()
    {
        var configuredRoots = Environment.GetEnvironmentVariable("PROJECT_INTELLIGENCE_ROOTS");
        if (string.IsNullOrWhiteSpace(configuredRoots))
        {
            return [];
        }

        var projects = new List<ProjectRoot>();
        foreach (var configuredRoot in configuredRoots.Split(
                     Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredRoot));
            if (!Directory.Exists(fullPath))
            {
                continue;
            }

            var directory = new DirectoryInfo(fullPath);
            var resolved = directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
            var canonicalPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved));

            if (projects.Any(project => PathsEqual(project.Path, canonicalPath)))
            {
                continue;
            }

            projects.Add(new ProjectRoot(new DirectoryInfo(canonicalPath).Name, canonicalPath));
        }

        return projects.OrderBy(project => project.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public string GetProjectRoot(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            throw new ArgumentException("A project path is required.", nameof(projectPath));
        }

        var requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath));
        var project = GetProjects().FirstOrDefault(candidate => PathsEqual(candidate.Path, requestedPath));

        return project?.Path
            ?? throw new UnauthorizedAccessException(
                "The requested project is not allowlisted. Add its directory to PROJECT_INTELLIGENCE_ROOTS and restart the server.");
    }

    public string ResolveProjectPath(string projectPath, string relativePath)
    {
        var root = GetProjectRoot(projectPath);
        if (Path.IsPathRooted(relativePath))
        {
            throw new UnauthorizedAccessException("Only paths relative to the selected project are allowed.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        var relative = Path.GetRelativePath(root, fullPath);
        if (relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new UnauthorizedAccessException("The requested path escapes the selected project.");
        }

        EnsureNoReparsePoints(root, fullPath);
        return fullPath;
    }

    public IEnumerable<string> EnumerateTextFiles(string projectPath)
    {
        var root = GetProjectRoot(projectPath);
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> entries;

            try
            {
                entries = Directory.EnumerateFileSystemEntries(current).ToArray();
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!IgnoredDirectories.Contains(Path.GetFileName(entry)))
                    {
                        pending.Push(entry);
                    }

                    continue;
                }

                if (TextExtensions.Contains(Path.GetExtension(entry)))
                {
                    yield return entry;
                }
            }
        }
    }

    public static string ToRelativePath(string projectRoot, string fullPath) =>
        Path.GetRelativePath(projectRoot, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void EnsureNoReparsePoints(string root, string targetPath)
    {
        var relative = Path.GetRelativePath(root, targetPath);
        var current = root;

        if (relative == ".")
        {
            return;
        }

        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                continue;
            }

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("Symbolic links and reparse points are not followed.");
            }
        }
    }
}
