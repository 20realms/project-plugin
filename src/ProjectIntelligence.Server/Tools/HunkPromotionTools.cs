using System.ComponentModel;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.DependencyAnalysis;
using ProjectIntelligence.Server.GitHub;
using ProjectIntelligence.Server.Promotion;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class HunkPromotionTools
{
    private const string Prefix = "project-intelligence/test/";
    private const string MarkerPath = ".project-intelligence/test-branch.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".csproj", ".props", ".targets", ".sln", ".json", ".md", ".yml", ".yaml", ".xml", ".config", ".gd", ".ts", ".js" };
    private static readonly HashSet<string> SharedBuildFiles = new(StringComparer.OrdinalIgnoreCase)
        { "global.json", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "NuGet.Config" };

    [McpServerTool, Description(
        "Compares a successful managed test branch with its Git merge base and returns deterministic, individually selectable change hunks plus project dependency candidates. " +
        "Use the returned hunk IDs with promote_selected_hunks. Does not write to GitHub.")]
    public static async Task<string> AnalyzePromotionChanges(
        [Description("Repository in owner/name format.")] string repository,
        [Description("Successful Project Intelligence test branch.")] string sourceBranch,
        [Description("The original base branch used to create the test branch, such as dev or main.")] string baseBranch,
        CancellationToken cancellationToken = default)
    {
        ValidateManagedBranch(sourceBranch);
        var client = new GitHubRepositoryClient();
        await VerifyManagedBranch(client, repository, sourceBranch, baseBranch, cancellationToken);
        var sourceHeadSha = await client.GetBranchHeadAsync(repository, sourceBranch, cancellationToken);
        await VerifySuccessfulBuild(client, repository, sourceBranch, sourceHeadSha, cancellationToken);
        var comparison = await client.CompareChangedFilesAsync(repository, baseBranch, sourceHeadSha, cancellationToken);
        var allPaths = await client.ListRepositoryPathsAsync(repository, sourceHeadSha, cancellationToken);
        var projectGraph = await BuildProjectGraph(client, repository, sourceHeadSha, allPaths, cancellationToken);
        var changedPaths = comparison.Files.Select(f => f.Path).ToArray();
        var dependencyPaths = FindDependencyClosure(projectGraph, changedPaths);
        var csharpPaths = allPaths.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (csharpPaths.Length > 500)
            throw new InvalidOperationException("C# dependency analysis is limited to 500 source files per repository snapshot.");
        var csharpSources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in csharpPaths)
        {
            var (content, _) = await client.ReadFileAsync(repository, sourceHeadSha, path, cancellationToken);
            csharpSources[path] = content;
        }
        var csharpAnalysis = CSharpDependencyAnalyzer.Analyze(
            csharpSources, changedPaths.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)));
        var dependencyCandidatePaths = changedPaths
            .Where(path => dependencyPaths.Contains(path) || SharedBuildFiles.Contains(Path.GetFileName(path)))
            .Concat(csharpAnalysis.ChangedDependencyCandidates)
            .ToHashSet(StringComparer.Ordinal);

        var fileResults = new List<object>();
        var allHunks = new List<ChangeHunk>();
        foreach (var file in comparison.Files)
        {
            ValidatePath(file.Path);
            if (file.Status is not ("modified" or "added" or "removed"))
            {
                fileResults.Add(new { path = file.Path, status = file.Status, supported = false,
                    reason = "Renames, copies, and other structural changes require manual review." });
                continue;
            }

            string before = "";
            string after = "";
            if (file.Status != "added")
                (before, _) = await client.ReadFileAsync(repository, comparison.MergeBaseSha, file.Path, cancellationToken);
            if (file.Status != "removed")
                (after, _) = await client.ReadFileAsync(repository, sourceHeadSha, file.Path, cancellationToken);

            var hunks = PromotionDiffEngine.CreateHunks(file.Path, before, after);
            allHunks.AddRange(hunks);
            fileResults.Add(new
            {
                path = file.Path,
                status = file.Status,
                supported = true,
                dependencyCandidate = dependencyCandidatePaths.Contains(file.Path),
                hunkCount = hunks.Count,
                hunks = hunks.Select(h => new {
                    h.Id, h.BaseStartLine, h.BaseLineCount, h.Preview,
                    addedLines = h.ReplacementLines.Length,
                    removedLines = h.OriginalLines.Length
                })
            });
        }

        return JsonSerializer.Serialize(new
        {
            repository, sourceBranch, baseBranch,
            mergeBaseSha = comparison.MergeBaseSha,
            sourceHeadSha,
            changedFileCount = comparison.Files.Count,
            selectableHunkCount = allHunks.Count,
            files = fileResults,
            dependencyAnalysis = new {
                projectSystem = "MSBuild project references, shared .NET build configuration, and conservative C# source references",
                candidatePaths = dependencyCandidatePaths.OrderBy(x => x).ToArray(),
                projectDependencyClosure = dependencyPaths.OrderBy(x => x).ToArray(),
                csharpDependencyFirstOrder = csharpAnalysis.DependencyFirstOrder,
                csharpEdges = csharpAnalysis.Edges,
                csharpLimitations = csharpAnalysis.Limitations,
                limitations = new[] {
                    "ProjectReference dependencies are discovered transitively from MSBuild project files.",
                    "C# matching is lexical and conservative; it can miss aliases, generated symbols, reflection, and semantic type resolution, or suggest false positives.",
                    "Deleted C# files cannot contribute declarations to the source snapshot.",
                    "For non-.NET engines, dependency candidates are heuristic and require agent review.",
                    "Only changed files produce selectable hunks; unchanged dependency files are shown for ordering context but are not copied."
                }
            },
            nextAction = "Review each hunk preview and dependency candidate. The C# dependency-first order is advisory. Select only correction-related hunk IDs, plus any required whole-file structural changes, then call promote_selected_hunks."
        }, Json);
    }

    [McpServerTool, Description(
        "Reconstructs a clean branch from the current base using only explicitly selected diff hunks from a successful managed test branch. " +
        "Applies hunks with exact-context validation, independently runs GitHub Actions, and opens a draft PR only after success. " +
        "Never merges automatically. Structural file additions/deletions require explicit whole-file selection.")]
    public static async Task<string> PromoteSelectedHunks(
        [Description("Repository in owner/name format.")] string repository,
        [Description("Successful Project Intelligence test branch.")] string sourceBranch,
        [Description("Exact source head SHA returned by analyze_promotion_changes.")] string expectedSourceHeadSha,
        [Description("Original base branch, normally dev or main.")] string baseBranch,
        [Description("JSON array of hunk IDs returned by analyze_promotion_changes.")] string selectedHunkIdsJson,
        [Description("JSON array of added/deleted file paths to promote as whole-file structural changes. Usually empty.")] string selectedStructuralPathsJson,
        [Description("Short correction summary for the draft pull request.")] string summary,
        CancellationToken cancellationToken = default)
    {
        ValidateManagedBranch(sourceBranch);
        if (string.IsNullOrWhiteSpace(expectedSourceHeadSha) || string.IsNullOrWhiteSpace(baseBranch) ||
            string.IsNullOrWhiteSpace(summary) || summary.Length > 200)
            throw new ArgumentException("Source SHA, base branch, and a summary of at most 200 characters are required.");
        var selectedIds = ReadStringArray(selectedHunkIdsJson, 1, 100, "hunk IDs");
        var structuralPaths = ReadStringArray(selectedStructuralPathsJson, 0, 20, "structural paths");
        if (selectedIds.Distinct(StringComparer.Ordinal).Count() != selectedIds.Length ||
            structuralPaths.Distinct(StringComparer.Ordinal).Count() != structuralPaths.Length)
            throw new ArgumentException("Selections cannot contain duplicates.");
        foreach (var path in structuralPaths) ValidatePath(path);

        var client = new GitHubRepositoryClient();
        await VerifyManagedBranch(client, repository, sourceBranch, baseBranch, cancellationToken);
        var actualHead = await client.GetBranchHeadAsync(repository, sourceBranch, cancellationToken);
        if (!string.Equals(actualHead, expectedSourceHeadSha, StringComparison.Ordinal))
            throw new InvalidOperationException("The successful source branch changed after analysis. Re-run analyze_promotion_changes.");
        await VerifySuccessfulBuild(client, repository, sourceBranch, actualHead, cancellationToken);

        var comparison = await client.CompareChangedFilesAsync(repository, baseBranch, actualHead, cancellationToken);
        var byPath = new Dictionary<string, (string Status, List<ChangeHunk> Hunks)>(StringComparer.Ordinal);
        var allHunks = new Dictionary<string, ChangeHunk>(StringComparer.Ordinal);
        foreach (var file in comparison.Files)
        {
            if (file.Status is not ("modified" or "added" or "removed")) continue;
            ValidatePath(file.Path);
            string before = ""; string after = "";
            if (file.Status != "added")
                (before, _) = await client.ReadFileAsync(repository, comparison.MergeBaseSha, file.Path, cancellationToken);
            if (file.Status != "removed")
                (after, _) = await client.ReadFileAsync(repository, actualHead, file.Path, cancellationToken);
            var hunks = PromotionDiffEngine.CreateHunks(file.Path, before, after).ToList();
            byPath[file.Path] = (file.Status, hunks);
            foreach (var hunk in hunks) allHunks.Add(hunk.Id, hunk);
        }

        foreach (var id in selectedIds)
            if (!allHunks.ContainsKey(id)) throw new ArgumentException($"Unknown or stale hunk ID: {id}");
        foreach (var path in structuralPaths)
        {
            if (!byPath.TryGetValue(path, out var file) || file.Status is not ("added" or "removed"))
                throw new ArgumentException($"Structural path is not an added/deleted file in this comparison: {path}");
            if (file.Hunks.Count != 1 || !selectedIds.Contains(file.Hunks[0].Id, StringComparer.Ordinal))
                throw new ArgumentException($"Select the single hunk ID for structural file {path} as well as listing its path.");
        }

        var chosen = selectedIds.Select(id => allHunks[id]).ToArray();
        if (chosen.Length == 0) throw new ArgumentException("At least one hunk must be selected.");
        var requiredStructuralPaths = chosen.Where(h => byPath[h.Path].Status is "added" or "removed")
            .Select(h => h.Path).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (!requiredStructuralPaths.SetEquals(structuralPaths))
            throw new ArgumentException("Every selected added/deleted file must be listed in selectedStructuralPathsJson, and no unrelated structural paths may be listed.");
        var created = await SafeEditingTools.CreateTestBranch(repository, baseBranch, cancellationToken);
        using var createdResult = JsonDocument.Parse(created);
        var promotionBranch = createdResult.RootElement.GetProperty("branch").GetString()!;

        foreach (var group in chosen.GroupBy(h => h.Path, StringComparer.Ordinal))
        {
            var file = byPath[group.Key];
            if (file.Status == "removed")
            {
                var (currentContent, sha) = await client.ReadFileAsync(repository, promotionBranch, group.Key, cancellationToken);
                var validatedResult = PromotionDiffEngine.ApplySelectedHunks(currentContent, group.ToArray());
                if (validatedResult.Length != 0)
                    throw new InvalidOperationException($"Selected deletion hunk for {group.Key} did not reconstruct an empty file. Promotion stopped.");
                await client.DeleteFileAsync(repository, promotionBranch, group.Key, sha,
                    $"fix: promote selected correction hunk in {group.Key}", cancellationToken);
                continue;
            }

            var baseContent = "";
            string? currentSha = null;
            try { (baseContent, currentSha) = await client.ReadFileAsync(repository, promotionBranch, group.Key, cancellationToken); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }

            var updated = PromotionDiffEngine.ApplySelectedHunks(baseContent, group.ToArray());
            if (currentSha is null)
                await client.CreateFileAsync(repository, promotionBranch, group.Key, updated,
                    $"fix: promote selected correction hunk in {group.Key}", cancellationToken);
            else
                await client.WriteFileAsync(repository, promotionBranch, group.Key, updated, currentSha,
                    $"fix: promote selected correction hunk in {group.Key}", cancellationToken);
        }

        var testJson = await BranchBuildTools.RunBranchTests(repository, promotionBranch, cancellationToken);
        using var test = JsonDocument.Parse(testJson);
        var passed = test.RootElement.GetProperty("passed").GetBoolean();
        if (!passed)
            return JsonSerializer.Serialize(new {
                promoted = false, sourceBranch, promotionBranch, baseBranch,
                selectedHunkIds = selectedIds, selectedStructuralPaths = structuralPaths,
                passed = false, workflowUrl = test.RootElement.GetProperty("workflowUrl").GetString(),
                diagnostics = test.RootElement.GetProperty("diagnostics"),
                message = "Hunk-level clean-branch verification failed. No pull request was created; the branch is retained for inspection."
            }, Json);

        var selectedSummary = chosen.Select(h => new { h.Id, h.Path, h.BaseStartLine, h.BaseLineCount }).ToArray();
        var pullRequestBody = BuildPullRequestBody(sourceBranch, expectedSourceHeadSha, baseBranch,
            selectedSummary.Select(h => $"{h.Path} (hunk {h.Id}, base line {h.BaseStartLine})").ToArray(),
            test.RootElement.GetProperty("workflowUrl").GetString());
        var pullRequestUrl = await client.CreatePullRequestAsync(repository, promotionBranch, baseBranch,
            $"fix: {summary}", pullRequestBody, cancellationToken);

        return JsonSerializer.Serialize(new {
            promoted = true, repository, sourceBranch, promotionBranch, baseBranch,
            selectedHunks = selectedSummary, selectedStructuralPaths = structuralPaths,
            passed = true, pullRequestUrl,
            workflowUrl = test.RootElement.GetProperty("workflowUrl").GetString(),
            mergeRequiresHumanApproval = true,
            message = "Only selected hunks were applied to a clean branch and independently passed CI. A draft pull request is ready for human review; no branch was merged."
        }, Json);
    }


    private static async Task VerifySuccessfulBuild(
        GitHubRepositoryClient client, string repository, string branch, string headSha, CancellationToken ct)
    {
        var run = await client.FindWorkflowRunAsync(repository, branch, headSha, ct);
        if (run is null || run.Value.Status != "completed" || run.Value.Conclusion != "success")
            throw new InvalidOperationException("The source branch does not have a completed successful GitHub Actions run for its exact current head SHA.");
    }

    private static async Task<Dictionary<string, string[]>> BuildProjectGraph(
        GitHubRepositoryClient client, string repository, string branch, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var projects = paths.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (projects.Length > 100)
            throw new InvalidOperationException("Dependency analysis is limited to 100 MSBuild projects per repository snapshot.");
        var graph = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var project in projects)
        {
            var (content, _) = await client.ReadFileAsync(repository, branch, project, ct);
            using var reader = new StringReader(content);
            using var xmlReader = XmlReader.Create(reader, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var document = XDocument.Load(xmlReader);
            var directory = Path.GetDirectoryName(project)?.Replace('\\', '/') ?? "";
            var references = document.Descendants().Where(e => e.Name.LocalName == "ProjectReference")
                .Select(e => (string?)e.Attribute("Include"))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => NormalizeRepositoryPath(directory, x!))
                .Where(x => projects.Contains(x, StringComparer.Ordinal))
                .ToArray();
            graph[project] = references;
        }
        return graph;
    }

    private static HashSet<string> FindDependencyClosure(
        Dictionary<string, string[]> graph, string[] changedPaths)
    {
        var projectPaths = graph.Keys.ToArray();
        var roots = changedPaths.Select(path => projectPaths
                .Where(project => IsWithinProject(path, project))
                .OrderByDescending(project => project.Length).FirstOrDefault())
            .Where(project => project is not null).Cast<string>().ToArray();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(roots);
        while (queue.Count > 0)
        {
            var project = queue.Dequeue();
            if (!visited.Add(project)) continue;
            if (graph.TryGetValue(project, out var references))
                foreach (var reference in references) queue.Enqueue(reference);
        }

        var directories = visited.Select(p => Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "")
            .Where(d => d.Length > 0).ToArray();
        var result = new HashSet<string>(visited, StringComparer.Ordinal);
        foreach (var path in changedPaths)
            if (directories.Any(directory => path.StartsWith(directory + "/", StringComparison.Ordinal)))
                result.Add(path);
        return result;
    }

    private static bool IsWithinProject(string filePath, string projectPath)
    {
        var directory = Path.GetDirectoryName(projectPath)?.Replace('\\', '/') ?? "";
        return filePath == projectPath || directory.Length == 0 || filePath.StartsWith(directory + "/", StringComparison.Ordinal);
    }

    private static string NormalizeRepositoryPath(string directory, string relative)
    {
        var parts = (directory.Length == 0 ? relative : directory + "/" + relative).Replace('\\', '/').Split('/');
        var stack = new List<string>();
        foreach (var part in parts)
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(part);
        }
        return string.Join('/', stack);
    }

    private static string[] ReadStringArray(string json, int min, int max, string label)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array ||
            document.RootElement.GetArrayLength() < min || document.RootElement.GetArrayLength() > max)
            throw new ArgumentException($"Provide between {min} and {max} {label}.");
        return document.RootElement.EnumerateArray().Select(x => x.GetString() ??
            throw new ArgumentException($"Every {label} entry must be a string.")).ToArray();
    }

    private static async Task VerifyManagedBranch(
        GitHubRepositoryClient client, string repository, string branch, string baseBranch, CancellationToken ct)
    {
        var (content, _) = await client.ReadFileAsync(repository, branch, MarkerPath, ct);
        using var marker = JsonDocument.Parse(content);
        var root = marker.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            root.GetProperty("managedBy").GetString() != "ProjectIntelligence" ||
            root.GetProperty("repository").GetString() != repository ||
            root.GetProperty("branch").GetString() != branch ||
            root.GetProperty("baseBranch").GetString() != baseBranch ||
            string.IsNullOrWhiteSpace(root.GetProperty("ownershipId").GetString()))
            throw new UnauthorizedAccessException("Test-branch ownership or original base-branch verification failed.");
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
            path.Split('/').Any(x => x is "" or "." or ".." ||
                x.Equals(".github", StringComparison.OrdinalIgnoreCase) ||
                x.Equals(".project-intelligence", StringComparison.OrdinalIgnoreCase)) ||
            !Extensions.Contains(Path.GetExtension(path)))
            throw new UnauthorizedAccessException($"Promotion path is not permitted: {path}");
    }

    private static string BuildPullRequestBody(string sourceBranch, string sourceSha, string baseBranch, string[] selections, string? workflowUrl) =>
        $"""
        ## Hunk-level verified correction

        Reconstructed from `{sourceBranch}` at `{sourceSha}` onto a clean `{baseBranch}` branch.

        ### Selected changes
        {string.Join(Environment.NewLine, selections.Select(p => "- " + p))}

        ### Verification
        - The reconstructed branch passed GitHub Actions independently.
        - Workflow: {workflowUrl}

        ### Safety
        - Unselected hunks and unrelated experimental commits were not promoted.
        - Exact old-line context was checked before each hunk was applied.
        - Project dependency candidates were available for review during analysis.
        - This is a draft pull request. Human review and merge are required.
        """;
}
