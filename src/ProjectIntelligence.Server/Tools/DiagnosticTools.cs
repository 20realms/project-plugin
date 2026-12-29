using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using ProjectIntelligence.Server.Diagnostics;

namespace ProjectIntelligence.Server.Tools;

[McpServerToolType]
public static class DiagnosticTools
{
    [McpServerTool, Description("Parses dotnet build/test output into structured compiler and analyzer diagnostics.")]
    public static string AnalyzeBuildOutput(
        [Description("Combined standard output and standard error from dotnet build or dotnet test.")] string output,
        [Description("Maximum diagnostics to return (1-1000).")] int maximum = 250)
    {
        var diagnostics = DotNetDiagnosticParser.Parse(output, maximum);
        return JsonSerializer.Serialize(new {
            diagnosticCount = diagnostics.Count,
            errors = diagnostics.Count(d => d.Severity == "error"),
            warnings = diagnostics.Count(d => d.Severity == "warning"),
            diagnostics,
            nextStep = diagnostics.Count == 0
                ? "No standard compiler diagnostics recognized; inspect restore and test-runner output."
                : "Read referenced files from the same test branch, prepare a minimal correction, stage it, and request approval before applying."
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
