using ProjectIntelligence.Server.Diagnostics;
using Xunit;

namespace ProjectIntelligence.Tests;

public sealed class DotNetDiagnosticParserTests
{
    [Fact]
    public void Parse_ExtractsCompilerErrorLocationAndCode()
    {
        const string output = "C:\\src\\Game.cs(12,8): error CS1002: ; expected [C:\\src\\Game.csproj]";
        var diagnostic = Assert.Single(DotNetDiagnosticParser.Parse(output));
        Assert.Equal("error", diagnostic.Severity);
        Assert.Equal("CS1002", diagnostic.Code);
        Assert.Equal(12, diagnostic.Line);
        Assert.Equal(8, diagnostic.Column);
        Assert.Equal("; expected", diagnostic.Message);
    }

    [Fact]
    public void Parse_ExtractsWarningsAndProjectLevelErrors()
    {
        const string output = "Program.cs(3,1): warning CS0219: Variable is assigned but never used\nerror NETSDK1004: Assets file not found";
        var result = DotNetDiagnosticParser.Parse(output);
        Assert.Equal(2, result.Count);
        Assert.Equal("warning", result[0].Severity);
        Assert.Equal("NETSDK1004", result[1].Code);
        Assert.Null(result[1].File);
    }

    [Fact]
    public void Parse_HandlesGitHubActionsTimestampAndErrorAnnotation()
    {
        const string output = "2026-12-29T12:56:50.8999953Z ##[error]/home/runner/work/game/Game.cs(7,4): error CS0103: The name 'Missing' does not exist";
        var diagnostic = Assert.Single(DotNetDiagnosticParser.Parse(output));
        Assert.Equal("CS0103", diagnostic.Code);
        Assert.Equal(7, diagnostic.Line);
        Assert.Equal(4, diagnostic.Column);
    }

    [Fact]
    public void Parse_IgnoresNonDiagnosticOutput() =>
        Assert.Empty(DotNetDiagnosticParser.Parse("Build succeeded.\n0 Warning(s)\n0 Error(s)"));
}
