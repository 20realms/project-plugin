using ProjectIntelligence.Server.Workspace;
using Xunit;

namespace ProjectIntelligence.Tests;

public sealed class DisposableBuildWorkspaceTests
{
    [Fact]
    public void Create_UsesUniqueOwnedDirectory_AndCleanupDeletesOnlyThatDirectory()
    {
        var first = DisposableBuildWorkspace.Create();
        var second = DisposableBuildWorkspace.Create();

        try
        {
            Assert.NotEqual(first.SessionId, second.SessionId);
            Assert.True(Directory.Exists(first.DirectoryPath));
            Assert.True(Directory.Exists(second.DirectoryPath));
            Assert.True(File.Exists(Path.Combine(first.DirectoryPath, ".project-intelligence-build-session")));

            Directory.CreateDirectory(first.ArtifactsPath);
            File.WriteAllText(Path.Combine(first.ArtifactsPath, "sample.dll"), "temporary");

            Assert.True(first.TryCleanup());
            Assert.False(Directory.Exists(first.DirectoryPath));
            Assert.True(Directory.Exists(second.DirectoryPath));
        }
        finally
        {
            first.TryCleanup();
            second.TryCleanup();
        }
    }

    [Fact]
    public void Cleanup_RefusesDirectoryWithoutMatchingOwnershipMarker()
    {
        var workspace = DisposableBuildWorkspace.Create();
        try
        {
            File.WriteAllText(
                Path.Combine(workspace.DirectoryPath, ".project-intelligence-build-session"),
                "not-the-session-id");

            Assert.False(workspace.TryCleanup());
            Assert.True(Directory.Exists(workspace.DirectoryPath));
        }
        finally
        {
            // Restore the valid marker only so this test-owned folder can be cleaned up.
            File.WriteAllText(
                Path.Combine(workspace.DirectoryPath, ".project-intelligence-build-session"),
                workspace.SessionId);
            Assert.True(workspace.TryCleanup());
        }
    }

    [Fact]
    public void Cleanup_RefusesWhenSessionDirectoryIsReplacedByLink()
    {
        var workspace = DisposableBuildWorkspace.Create();
        var externalDirectory = Path.Combine(Path.GetTempPath(), $"pi-external-{Guid.NewGuid():N}");
        Directory.CreateDirectory(externalDirectory);
        var externalFile = Path.Combine(externalDirectory, "keep.txt");
        File.WriteAllText(externalFile, "must survive");

        try
        {
            Assert.True(workspace.TryCleanup());
            Directory.CreateSymbolicLink(workspace.DirectoryPath, externalDirectory);

            Assert.False(workspace.TryCleanup());
            Assert.True(File.Exists(externalFile));
        }
        finally
        {
            if (Directory.Exists(workspace.DirectoryPath) &&
                (File.GetAttributes(workspace.DirectoryPath) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(workspace.DirectoryPath);
            }

            if (Directory.Exists(externalDirectory))
            {
                Directory.Delete(externalDirectory, recursive: true);
            }
        }
    }
}
