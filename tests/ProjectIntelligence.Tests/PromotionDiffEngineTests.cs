using ProjectIntelligence.Server.Promotion;
using Xunit;

namespace ProjectIntelligence.Tests;

public sealed class PromotionDiffEngineTests
{
    [Fact]
    public void CreateHunks_SplitsIndependentChangesSeparatedByMoreThanSixLines()
    {
        var original = string.Join("\n", new[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J" });
        var changed = string.Join("\n", new[] { "A", "B changed", "C", "D", "E", "F", "G", "H", "I", "J changed" });

        var hunks = PromotionDiffEngine.CreateHunks("Example.cs", original, changed);

        Assert.Equal(2, hunks.Count);
        Assert.All(hunks, hunk => Assert.NotEmpty(hunk.Id));
    }

    [Fact]
    public void ApplySelectedHunks_ChangesOnlySelectedSection()
    {
        var original = "alpha\nbeta\ngamma\ndelta\nepsilon\nzeta\neta\ntheta\nlambda\niota\nkappa";
        var changed = "alpha\nBETA\ngamma\ndelta\nepsilon\nzeta\neta\ntheta\nlambda\nIOTA\nkappa";
        var hunks = PromotionDiffEngine.CreateHunks("Example.cs", original, changed);

        var result = PromotionDiffEngine.ApplySelectedHunks(original, [hunks[0]]);

        Assert.Contains("BETA", result);
        Assert.Contains("iota", result);
        Assert.DoesNotContain("IOTA", result);
    }

    [Fact]
    public void ApplySelectedHunks_RejectsStaleOrModifiedContext()
    {
        var hunks = PromotionDiffEngine.CreateHunks("Example.cs", "first\nsecond\nthird", "first\nSECOND\nthird");

        Assert.Throws<InvalidOperationException>(() =>
            PromotionDiffEngine.ApplySelectedHunks("first\nchanged\nthird", hunks));
    }

    [Fact]
    public void CreateHunks_ProducesOneHunkForWholeFileFallback()
    {
        var original = string.Join("\n", Enumerable.Range(0, 1500));
        var changed = string.Join("\n", Enumerable.Range(0, 1500).Select(x => x == 700 ? "changed" : x.ToString()));

        var hunks = PromotionDiffEngine.CreateHunks("Large.cs", original, changed);

        Assert.Single(hunks);
        Assert.Contains("700", hunks[0].OriginalLines);
        Assert.Contains("changed", hunks[0].ReplacementLines);
    }

    [Fact]
    public void ApplySelectedHunks_PreservesTrailingNewline()
    {
        var hunks = PromotionDiffEngine.CreateHunks("Example.cs", "first\nsecond\n", "first\nSECOND\n");

        var result = PromotionDiffEngine.ApplySelectedHunks("first\nsecond\n", hunks);

        Assert.Equal("first\nSECOND\n", result);
    }
}
