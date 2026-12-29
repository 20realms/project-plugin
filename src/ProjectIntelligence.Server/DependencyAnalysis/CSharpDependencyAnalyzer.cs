using System.Text.RegularExpressions;

namespace ProjectIntelligence.Server.DependencyAnalysis;

/// <summary>
/// Conservative source-level dependency discovery for repository snapshots.
/// This is intentionally a candidate generator, not a compiler or a semantic binding engine.
/// </summary>
public static partial class CSharpDependencyAnalyzer
{
    private const int MaximumSourceFiles = 500;
    private const int MaximumSourceCharacters = 1_000_000;

    private static readonly Regex NamespacePattern = new(
        @"\bnamespace\s+([A-Za-z_][A-Za-z0-9_.]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UsingPattern = new(
        @"^\s*using\s+(?:static\s+)?(?:[A-Za-z_][A-Za-z0-9_]*\s*=\s*)?([A-Za-z_][A-Za-z0-9_.]*)\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex TypePattern = new(
        @"\b(?:class|struct|interface|enum|record|delegate)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IdentifierPattern = new(
        @"\b[A-Za-z_][A-Za-z0-9_]*\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static CSharpDependencyResult Analyze(
        IReadOnlyDictionary<string, string> sourceFiles,
        IEnumerable<string> changedPaths)
    {
        if (sourceFiles.Count > MaximumSourceFiles)
            throw new InvalidOperationException($"C# dependency analysis is limited to {MaximumSourceFiles} source files.");

        if (sourceFiles.Any(pair => pair.Value.Length > MaximumSourceCharacters))
            throw new InvalidOperationException($"C# dependency analysis is limited to {MaximumSourceCharacters} characters per file.");

        var files = sourceFiles
            .Where(pair => pair.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => Parse(pair.Key, pair.Value))
            .ToArray();

        var typeOwners = files
            .SelectMany(file => file.Types.Select(type => (type, file.Path)))
            .GroupBy(item => item.type, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Path).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        var namespaceOwners = files
            .Where(file => file.Namespace.Length > 0)
            .GroupBy(file => file.Namespace, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(file => file.Path).ToArray(), StringComparer.Ordinal);

        var edges = files.ToDictionary(file => file.Path, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var identifier in file.Identifiers)
            {
                if (!typeOwners.TryGetValue(identifier, out var owners)) continue;
                foreach (var owner in owners)
                    if (!string.Equals(owner, file.Path, StringComparison.Ordinal))
                        edges[file.Path].Add(owner);
            }

            foreach (var importedNamespace in file.Usings)
            {
                if (!namespaceOwners.TryGetValue(importedNamespace, out var owners)) continue;
                foreach (var owner in owners)
                    if (!string.Equals(owner, file.Path, StringComparison.Ordinal))
                        edges[file.Path].Add(owner);
            }
        }

        var roots = changedPaths
            .Where(path => edges.ContainsKey(path))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var closure = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(roots);
        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            if (!closure.Add(path)) continue;
            foreach (var dependency in edges[path].OrderBy(x => x, StringComparer.Ordinal))
                queue.Enqueue(dependency);
        }

        var ordered = TopologicalOrder(closure, edges);
        var changed = changedPaths.ToHashSet(StringComparer.Ordinal);
        var changedCandidates = ordered.Where(changed.Contains).ToArray();
        var relationships = roots.SelectMany(root => ReachableEdges(root, edges, closure))
            .Distinct()
            .OrderBy(edge => edge.Dependent, StringComparer.Ordinal)
            .ThenBy(edge => edge.Dependency, StringComparer.Ordinal)
            .Select(edge => new CSharpDependencyEdge(edge.Dependent, edge.Dependency))
            .ToArray();

        return new CSharpDependencyResult(
            changedCandidates,
            ordered,
            relationships,
            "Conservative identifier and using-namespace matching. Results may contain false positives and do not replace compiler or IDE semantic analysis.");
    }

    private static ParsedFile Parse(string path, string content)
    {
        var code = MaskCommentsAndLiterals(content);
        var namespaceName = NamespacePattern.Match(code) is { Success: true } ns ? ns.Groups[1].Value : "";
        var usings = UsingPattern.Matches(code).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var types = TypePattern.Matches(code).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var identifiers = IdentifierPattern.Matches(code).Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        return new ParsedFile(path, namespaceName, usings, types, identifiers);
    }

    private static string MaskCommentsAndLiterals(string source)
    {
        var chars = source.ToCharArray();
        var state = 0; // 0 code, 1 line comment, 2 block comment, 3 string, 4 char
        var verbatim = false;
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            var next = i + 1 < chars.Length ? chars[i + 1] : '\0';
            if (state == 0)
            {
                if (c == '/' && next == '/') { chars[i] = chars[i + 1] = ' '; i++; state = 1; continue; }
                if (c == '/' && next == '*') { chars[i] = chars[i + 1] = ' '; i++; state = 2; continue; }
                if (c == '"') { verbatim = i > 0 && chars[i - 1] == '@'; chars[i] = ' '; state = 3; continue; }
                if (c == '\'') { chars[i] = ' '; state = 4; continue; }
            }
            else if (state == 1)
            {
                if (c == '\n') state = 0; else chars[i] = ' ';
            }
            else if (state == 2)
            {
                if (c == '*' && next == '/') { chars[i] = chars[i + 1] = ' '; i++; state = 0; }
                else if (c != '\n') chars[i] = ' ';
            }
            else
            {
                if (c == '\\' && !verbatim && i + 1 < chars.Length) { chars[i] = chars[i + 1] = ' '; i++; continue; }
                if (state == 3 && c == '"' && verbatim && next == '"') { chars[i] = chars[i + 1] = ' '; i++; continue; }
                if ((state == 3 && c == '"') || (state == 4 && c == '\'')) { chars[i] = ' '; state = 0; }
                else if (c != '\n') chars[i] = ' ';
            }
        }
        return new string(chars);
    }

    private static string[] TopologicalOrder(HashSet<string> closure, Dictionary<string, HashSet<string>> edges)
    {
        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string path)
        {
            if (visited.Contains(path) || !active.Add(path)) return;
            foreach (var dependency in edges[path].Where(closure.Contains).OrderBy(x => x, StringComparer.Ordinal))
                Visit(dependency);
            active.Remove(path);
            visited.Add(path);
            result.Add(path);
        }
        foreach (var path in closure.OrderBy(x => x, StringComparer.Ordinal)) Visit(path);
        return result.ToArray();
    }

    private static IEnumerable<(string Dependent, string Dependency)> ReachableEdges(
        string root, Dictionary<string, HashSet<string>> edges, HashSet<string> closure)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var dependent = queue.Dequeue();
            if (!visited.Add(dependent)) continue;
            foreach (var dependency in edges[dependent].Where(closure.Contains))
            {
                yield return (dependent, dependency);
                queue.Enqueue(dependency);
            }
        }
    }

    private sealed record ParsedFile(
        string Path, string Namespace, HashSet<string> Usings,
        HashSet<string> Types, HashSet<string> Identifiers);
}

public sealed record CSharpDependencyEdge(string Dependent, string Dependency);

public sealed record CSharpDependencyResult(
    string[] ChangedDependencyCandidates,
    string[] DependencyFirstOrder,
    CSharpDependencyEdge[] Edges,
    string Limitations);
