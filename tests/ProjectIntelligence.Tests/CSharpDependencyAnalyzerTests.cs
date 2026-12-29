using ProjectIntelligence.Server.DependencyAnalysis;
using Xunit;

namespace ProjectIntelligence.Tests;

public sealed class CSharpDependencyAnalyzerTests
{
    [Fact]
    public void Analyze_FindsReferencedTypesAndOrdersDependenciesFirst()
    {
        var sources = new Dictionary<string, string>
        {
            ["Game/Player.cs"] = """
                namespace Game;
                using Shared;
                public sealed class Player
                {
                    private Inventory _inventory = new();
                }
                """,
            ["Shared/Inventory.cs"] = """
                namespace Shared;
                public sealed class Inventory { }
                """,
            ["Shared/Unused.cs"] = """
                namespace Shared;
                public sealed class Unused { }
                """
        };

        var result = CSharpDependencyAnalyzer.Analyze(sources, ["Game/Player.cs"]);

        Assert.Contains("Shared/Inventory.cs", result.DependencyFirstOrder);
        Assert.Equal("Shared/Inventory.cs", result.DependencyFirstOrder[0]);
        Assert.Equal("Game/Player.cs", result.DependencyFirstOrder[^1]);
        Assert.DoesNotContain("Shared/Unused.cs", result.DependencyFirstOrder);
        Assert.Contains(result.Edges, edge =>
            edge.Dependent == "Game/Player.cs" && edge.Dependency == "Shared/Inventory.cs");
    }

    [Fact]
    public void Analyze_IgnoresTypeNamesInsideCommentsAndStringLiterals()
    {
        var sources = new Dictionary<string, string>
        {
            ["Game/Player.cs"] = """
                namespace Game;
                public sealed class Player
                {
                    // Inventory is only mentioned in this comment.
                    private string _note = "Inventory";
                }
                """,
            ["Shared/Inventory.cs"] = """
                namespace Shared;
                public sealed class Inventory { }
                """
        };

        var result = CSharpDependencyAnalyzer.Analyze(sources, ["Game/Player.cs"]);

        Assert.Single(result.DependencyFirstOrder);
        Assert.Equal("Game/Player.cs", result.DependencyFirstOrder[0]);
    }

    [Fact]
    public void Analyze_ReturnsOnlyChangedFilesFromDependencyClosureAsPromotionCandidates()
    {
        var sources = new Dictionary<string, string>
        {
            ["Game/Player.cs"] = """\n                namespace Game;\n                using Shared;\n                public class Player { Inventory Item = new(); }\n                """,
            ["Shared/Inventory.cs"] = """\n                namespace Shared;\n                public class Inventory { }\n                """
        };

        var result = CSharpDependencyAnalyzer.Analyze(
            sources, ["Game/Player.cs", "Shared/Inventory.cs"]);

        Assert.Equal(
            new[] { "Shared/Inventory.cs", "Game/Player.cs" },
            result.ChangedDependencyCandidates);
    }

    [Fact]
    public void Analyze_RejectsOversizedRepositorySnapshot()
    {
        var sources = Enumerable.Range(0, 501)
            .ToDictionary(i => $"Source{i}.cs", _ => "public class Example { }");

        Assert.Throws<InvalidOperationException>(() =>
            CSharpDependencyAnalyzer.Analyze(sources, ["Source0.cs"]));
    }
}
