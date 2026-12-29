using System.Security.Cryptography;
using System.Text;

namespace ProjectIntelligence.Server.Promotion;

public sealed record ChangeHunk(
    string Id, string Path, int BaseStartIndex, int BaseStartLine, int BaseLineCount,
    string[] OriginalLines, string[] ReplacementLines, string Preview);

public static class PromotionDiffEngine
{
    private const int MaximumLcsCells = 2_000_000;
    private const int MergeGapLines = 3;

    public static IReadOnlyList<ChangeHunk> CreateHunks(string path, string baseContent, string sourceContent)
    {
        if (baseContent == sourceContent) return [];
        var oldLines = Split(baseContent);
        var newLines = Split(sourceContent);
        if (oldLines.Length > 10000 || newLines.Length > 10000 || (long)oldLines.Length * newLines.Length > MaximumLcsCells)
            return [CreateWholeFileHunk(path, oldLines, newLines)];

        var lcs = new int[oldLines.Length + 1, newLines.Length + 1];
        for (var i = oldLines.Length - 1; i >= 0; i--)
            for (var j = newLines.Length - 1; j >= 0; j--)
                lcs[i, j] = oldLines[i] == newLines[j]
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var edits = new List<(char Kind, string Line)>();
        var oi = 0; var ni = 0;
        while (oi < oldLines.Length || ni < newLines.Length)
        {
            if (oi < oldLines.Length && ni < newLines.Length && oldLines[oi] == newLines[ni])
            {
                edits.Add(('=', oldLines[oi++])); ni++;
            }
            else if (ni < newLines.Length && (oi == oldLines.Length || lcs[oi, ni + 1] >= lcs[oi + 1, ni]))
                edits.Add(('+', newLines[ni++]));
            else
                edits.Add(('-', oldLines[oi++]));
        }

        var result = new List<ChangeHunk>();
        var oldPosition = 0;
        var active = false;
        var start = 0;
        var removed = new List<string>();
        var inserted = new List<string>();
        var pendingEquals = new List<string>();

        void Flush()
        {
            if (!active) return;
            var original = removed.Concat(pendingEquals).ToArray();
            var replacement = inserted.Concat(pendingEquals).ToArray();
            result.Add(BuildHunk(path, start, original, replacement));
            removed.Clear(); inserted.Clear(); pendingEquals.Clear(); active = false;
        }

        foreach (var edit in edits)
        {
            if (edit.Kind == '=')
            {
                if (active)
                {
                    pendingEquals.Add(edit.Line);
                    if (pendingEquals.Count > MergeGapLines)
                    {
                        pendingEquals.RemoveAt(pendingEquals.Count - 1);
                        Flush();
                        oldPosition++;
                    }
                    else oldPosition++;
                }
                else oldPosition++;
                continue;
            }

            if (!active) { active = true; start = oldPosition; }
            else if (pendingEquals.Count > 0)
            {
                removed.AddRange(pendingEquals);
                inserted.AddRange(pendingEquals);
                pendingEquals.Clear();
            }
            if (edit.Kind == '-') { removed.Add(edit.Line); oldPosition++; }
            else inserted.Add(edit.Line);
        }
        if (pendingEquals.Count > MergeGapLines)
            pendingEquals.RemoveRange(MergeGapLines, pendingEquals.Count - MergeGapLines);
        Flush();
        return result;
    }

    public static string ApplySelectedHunks(string baseContent, IReadOnlyList<ChangeHunk> hunks)
    {
        var lines = Split(baseContent).ToList();
        foreach (var hunk in hunks.OrderByDescending(h => h.BaseStartIndex))
        {
            if (hunk.BaseStartIndex < 0 || hunk.BaseStartIndex + hunk.OriginalLines.Length > lines.Count)
                throw new InvalidOperationException($"Hunk {hunk.Id} no longer fits the base file.");
            var actual = lines.Skip(hunk.BaseStartIndex).Take(hunk.OriginalLines.Length).ToArray();
            if (!actual.SequenceEqual(hunk.OriginalLines, StringComparer.Ordinal))
                throw new InvalidOperationException($"Hunk {hunk.Id} failed exact context validation. The base file changed or the hunk is stale.");
            lines.RemoveRange(hunk.BaseStartIndex, hunk.OriginalLines.Length);
            lines.InsertRange(hunk.BaseStartIndex, hunk.ReplacementLines);
        }
        var output = string.Join("\n", lines);
        return baseContent.Contains("\r\n", StringComparison.Ordinal)
            ? output.Replace("\n", "\r\n", StringComparison.Ordinal)
            : output;
    }

    private static ChangeHunk CreateWholeFileHunk(string path, string[] oldLines, string[] newLines) =>
        BuildHunk(path, 0, oldLines, newLines);

    private static ChangeHunk BuildHunk(string path, int start, string[] original, string[] replacement)
    {
        var material = path + "\0" + start + "\0" + string.Join("\n", original) + "\0=>\0" + string.Join("\n", replacement);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)))[..16].ToLowerInvariant();
        var preview = string.Join("\n", original.Select(x => "- " + x).Concat(replacement.Select(x => "+ " + x)));
        if (preview.Length > 1600) preview = preview[..1600] + "\n[preview truncated]";
        return new ChangeHunk(id, path, start, start + 1, original.Length, original, replacement, preview);
    }

    private static string[] Split(string content) => content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
}
