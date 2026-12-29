using System.Text.RegularExpressions;

namespace ProjectIntelligence.Server.Diagnostics;

public sealed record BuildDiagnostic(string Severity, string Code, string Message, string? File, int? Line, int? Column, string Raw);

public static partial class DotNetDiagnosticParser
{
    [GeneratedRegex(@"^(?:(?<file>.+?)\((?<line>\d+),(?<column>\d+)\):\s*)?(?<severity>error|warning)\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[[^\]]+\])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static IReadOnlyList<BuildDiagnostic> Parse(string? output, int maximum = 250)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        if (maximum is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(maximum));
        var results = new List<BuildDiagnostic>();
        foreach (var line in output.Split('\n'))
        {
            var raw = line.TrimEnd('\r');
            var normalized = raw;
            var annotation = normalized.IndexOf("##[error]", StringComparison.OrdinalIgnoreCase);
            if (annotation < 0) annotation = normalized.IndexOf("##[warning]", StringComparison.OrdinalIgnoreCase);
            if (annotation >= 0) normalized = normalized[(annotation + (normalized.AsSpan(annotation).StartsWith("##[error]", StringComparison.OrdinalIgnoreCase) ? 9 : 11))..];
            else
            {
                var timestampEnd = normalized.IndexOf("Z ", StringComparison.Ordinal);
                if (timestampEnd > 0 && normalized.StartsWith("20", StringComparison.Ordinal))
                    normalized = normalized[(timestampEnd + 2)..];
            }
            var match = Pattern().Match(normalized.TrimStart());
            if (!match.Success) continue;
            results.Add(new BuildDiagnostic(match.Groups["severity"].Value.ToLowerInvariant(),
                match.Groups["code"].Value, match.Groups["message"].Value.Trim(),
                match.Groups["file"].Success ? match.Groups["file"].Value.Trim() : null,
                Number(match.Groups["line"].Value), Number(match.Groups["column"].Value), raw));
            if (results.Count >= maximum) break;
        }
        return results;
    }

    private static int? Number(string value) => int.TryParse(value, out var number) ? number : null;
}
