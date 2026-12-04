using System.Text;

namespace PrReview.Core.Diff;

public enum DiffOp { Equal, Insert, Delete }

/// <param name="BeforeLine">1-based line in the old file (0 for inserts).</param>
/// <param name="AfterLine">1-based line in the new file (0 for deletes).</param>
public sealed record DiffLine(DiffOp Op, string Text, int BeforeLine, int AfterLine);

public sealed record DiffResult(IReadOnlyList<DiffLine> Lines)
{
    public int Added => Lines.Count(l => l.Op == DiffOp.Insert);
    public int Removed => Lines.Count(l => l.Op == DiffOp.Delete);

    /// <summary>1-based line numbers in the new file that were added or changed.</summary>
    public IReadOnlySet<int> AddedAfterLines => Lines.Where(l => l.Op == DiffOp.Insert).Select(l => l.AfterLine).ToHashSet();
}

/// <summary>
/// Minimal LCS line diff, dependency-free and fully offline. The common head and tail of the two
/// versions are skipped first, so the O(n*m) table only covers the part that actually differs, and
/// a rewrite too large to align is reported as "old lines removed, new lines added" instead of
/// exhausting memory on a generated or vendored file.
/// </summary>
public static class LineDiff
{
    public static string[] SplitLines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    /// <summary>Largest LCS table we will allocate (cells of 4 bytes, so about 16 MB).</summary>
    private const long MaxCells = 4_000_000;

    public static DiffResult Compute(string? before, string? after)
    {
        var a = SplitLines(before);
        var b = SplitLines(after);

        var head = 0;
        while (head < a.Length && head < b.Length && a[head] == b[head]) head++;
        var tail = 0;
        while (tail < a.Length - head && tail < b.Length - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;

        var lines = new List<DiffLine>(a.Length + b.Length);
        for (var i = 0; i < head; i++) lines.Add(new(DiffOp.Equal, a[i], i + 1, i + 1));

        // n and m are the lengths of the middle parts that differ.
        int n = a.Length - head - tail, m = b.Length - head - tail, x = 0, y = 0;
        if ((long)n * m <= MaxCells)
        {
            var lcs = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
                for (var j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[head + i] == b[head + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

            while (x < n && y < m)
            {
                if (a[head + x] == b[head + y]) { lines.Add(new(DiffOp.Equal, a[head + x], head + x + 1, head + y + 1)); x++; y++; }
                else if (lcs[x + 1, y] >= lcs[x, y + 1]) { lines.Add(new(DiffOp.Delete, a[head + x], head + x + 1, 0)); x++; }
                else { lines.Add(new(DiffOp.Insert, b[head + y], 0, head + y + 1)); y++; }
            }
        }
        for (; x < n; x++) lines.Add(new(DiffOp.Delete, a[head + x], head + x + 1, 0));
        for (; y < m; y++) lines.Add(new(DiffOp.Insert, b[head + y], 0, head + y + 1));

        for (var i = tail; i > 0; i--) lines.Add(new(DiffOp.Equal, a[^i], a.Length - i + 1, b.Length - i + 1));
        return new DiffResult(lines);
    }

    /// <summary>Unified diff with context, used as grounding for LLM providers.</summary>
    public static string ToUnified(string path, DiffResult diff, int context = 3)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{path}").AppendLine($"+++ b/{path}");
        var lines = diff.Lines;
        var changed = lines.Select((l, i) => (l, i)).Where(t => t.l.Op != DiffOp.Equal).Select(t => t.i).ToList();
        if (changed.Count == 0) return sb.ToString();

        var start = 0;
        while (start < changed.Count)
        {
            var end = start;
            while (end + 1 < changed.Count && changed[end + 1] - changed[end] <= context * 2) end++;
            var from = Math.Max(0, changed[start] - context);
            var to = Math.Min(lines.Count - 1, changed[end] + context);
            var firstBefore = lines.Skip(from).FirstOrDefault(l => l.BeforeLine > 0)?.BeforeLine ?? 0;
            var firstAfter = lines.Skip(from).FirstOrDefault(l => l.AfterLine > 0)?.AfterLine ?? 0;
            sb.AppendLine($"@@ -{firstBefore} +{firstAfter} @@");
            for (var i = from; i <= to; i++)
            {
                var l = lines[i];
                sb.Append(l.Op switch { DiffOp.Insert => '+', DiffOp.Delete => '-', _ => ' ' }).AppendLine(l.Text);
            }
            start = end + 1;
        }
        return sb.ToString();
    }
}
