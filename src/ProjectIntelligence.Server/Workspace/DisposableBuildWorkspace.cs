using System.Security.Cryptography;
using System.Text;

namespace ProjectIntelligence.Server.Workspace;

/// <summary>
/// Owns one disposable build session beneath the operating system temporary directory.
/// Cleanup is allowed only for a direct child created by this type with a matching marker.
/// </summary>
public sealed class DisposableBuildWorkspace
{
    private const string ProductDirectoryName = "ProjectIntelligence";
    private const string SessionsDirectoryName = "owned-builds";
    private const string MarkerFileName = ".project-intelligence-build-session";
    private readonly string _sessionsRoot;

    public string SessionId { get; }
    public string DirectoryPath { get; }
    public string ArtifactsPath => Path.Combine(DirectoryPath, "artifacts");
    public string NuGetPackagesPath => Path.Combine(DirectoryPath, "nuget");
    public string DotNetHomePath => Path.Combine(DirectoryPath, "dotnet-home");
    public string TestResultsPath => Path.Combine(DirectoryPath, "test-results");
    public string SourcePath => Path.Combine(DirectoryPath, "source");
    public string ArchivePath => Path.Combine(DirectoryPath, "source.zip");

    private DisposableBuildWorkspace(string sessionsRoot, string sessionId, string directoryPath)
    {
        _sessionsRoot = sessionsRoot;
        SessionId = sessionId;
        DirectoryPath = directoryPath;
    }

    public static DisposableBuildWorkspace Create()
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var productRoot = Path.Combine(tempRoot, ProductDirectoryName);
        var sessionsRoot = Path.Combine(productRoot, SessionsDirectoryName);

        EnsureDirectoryIsNotReparsePoint(tempRoot);
        Directory.CreateDirectory(productRoot);
        EnsureDirectoryIsNotReparsePoint(productRoot);
        Directory.CreateDirectory(sessionsRoot);
        EnsureDirectoryIsNotReparsePoint(sessionsRoot);

        var sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var sessionPath = Path.Combine(sessionsRoot, sessionId);
        Directory.CreateDirectory(sessionPath);

        try
        {
            EnsureDirectoryIsNotReparsePoint(sessionPath);
            var markerPath = Path.Combine(sessionPath, MarkerFileName);
            File.WriteAllText(markerPath, sessionId, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return new DisposableBuildWorkspace(sessionsRoot, sessionId, sessionPath);
        }
        catch
        {
            // Never traverse a directory that may have been replaced with a link.
            if (Directory.Exists(sessionPath) && !IsReparsePoint(sessionPath))
            {
                DeleteTreeWithoutFollowingLinks(sessionPath);
            }

            throw;
        }
    }

    /// <summary>
    /// Deletes only this session directory. Returns false if ownership or path checks fail.
    /// </summary>
    public bool TryCleanup()
    {
        try
        {
            var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_sessionsRoot));
            var canonicalSession = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DirectoryPath));
            if (!string.Equals(
                    Path.GetDirectoryName(canonicalSession),
                    canonicalRoot,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return false;
            }

            if (!Directory.Exists(canonicalSession))
            {
                return true;
            }

            EnsureDirectoryIsNotReparsePoint(Path.GetFullPath(Path.GetTempPath()));
            EnsureDirectoryIsNotReparsePoint(Path.Combine(Path.GetFullPath(Path.GetTempPath()), ProductDirectoryName));
            EnsureDirectoryIsNotReparsePoint(canonicalRoot);
            EnsureDirectoryIsNotReparsePoint(canonicalSession);

            var markerPath = Path.Combine(canonicalSession, MarkerFileName);
            if (!File.Exists(markerPath) || IsReparsePoint(markerPath))
            {
                return false;
            }

            var marker = File.ReadAllText(markerPath, Encoding.UTF8);
            if (!string.Equals(marker, SessionId, StringComparison.Ordinal))
            {
                return false;
            }

            DeleteTreeWithoutFollowingLinks(canonicalSession);
            return !Directory.Exists(canonicalSession);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void EnsureDirectoryIsNotReparsePoint(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException(path);
        }

        if (IsReparsePoint(path))
        {
            throw new UnauthorizedAccessException("Build workspace paths cannot contain symbolic links or reparse points.");
        }
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void DeleteTreeWithoutFollowingLinks(string directoryPath)
    {
        // Re-check at every recursion boundary before enumerating a directory.
        if (IsReparsePoint(directoryPath))
        {
            throw new UnauthorizedAccessException("Refusing to traverse a symbolic link during build cleanup.");
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            var attributes = File.GetAttributes(entry);
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            var isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;

            if (isDirectory && !isReparsePoint)
            {
                DeleteTreeWithoutFollowingLinks(entry);
            }
            else if (isDirectory)
            {
                Directory.Delete(entry, recursive: false);
            }
            else
            {
                File.Delete(entry);
            }
        }

        Directory.Delete(directoryPath, recursive: false);
    }
}
