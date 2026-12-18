using System.Text;

namespace WabbajackPreprocessor.Core.ChangedFiles;

public enum DiffOp { Same, Removed, Added }

/// <summary>One line of a diff. Line numbers are 1-based; a removed line has no new
/// number and an added line no old number.</summary>
public sealed record DiffLine(DiffOp Op, string Text, int? OldLine, int? NewLine);

/// <summary>Line diff for showing how a changed config file differs from the original.</summary>
public static class TextDiff
{
    /// <summary>Treats data as text when it starts with a UTF-16/UTF-32 byte-order mark,
    /// or when its first 8 KB contain no NUL byte (binary formats almost always do; text
    /// in UTF-8 or a legacy code page never does).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])
        || !data[..Math.Min(data.Length, 8192)].Contains((byte)0);

    /// <summary>Decodes honoring a byte-order mark, else as UTF-8.</summary>
    public static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static string[] SplitLines(string text)
    {
        if (text.Length == 0)
            return [];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return text.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    public static IReadOnlyList<DiffLine> Compute(string oldText, string newText, int maxEdits = 4000) =>
        Compute(SplitLines(oldText), SplitLines(newText), maxEdits);

    /// <summary>
    /// Myers' O(ND) diff. Memory grows with the square of the number of edits, so past
    /// <paramref name="maxEdits"/> it gives up and reports every old line removed and
    /// every new line added: still correct, just not minimal.
    /// </summary>
    public static IReadOnlyList<DiffLine> Compute(IReadOnlyList<string> a, IReadOnlyList<string> b, int maxEdits = 4000)
    {
        int n = a.Count, m = b.Count;
        var maxD = Math.Min(n + m, maxEdits);
        var off = maxD + 1;
        var v = new int[2 * maxD + 3];
        var trace = new List<int[]>();

        for (var d = 0; d <= maxD; d++)
        {
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[off + k - 1] < v[off + k + 1])
                    ? v[off + k + 1]
                    : v[off + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }
                v[off + k] = x;
                if (x >= n && y >= m)
                    return Number(Backtrack(trace, a, b));
            }
            trace.Add(v[(off - d)..(off + d + 1)]);
        }

        // Too different for a minimal diff within budget.
        var fallback = a.Select(l => (DiffOp.Removed, l)).Concat(b.Select(l => (DiffOp.Added, l)));
        return Number(fallback.ToList());
    }

    /// <summary>Walks the recorded frontiers back from the end. trace[d] holds the
    /// furthest x per diagonal k after d edits, at index k + d.</summary>
    private static List<(DiffOp, string)> Backtrack(List<int[]> trace, IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var result = new List<(DiffOp, string)>();
        int x = a.Count, y = b.Count;
        for (var d = trace.Count; d > 0; d--)
        {
            var prev = trace[d - 1]; // frontier after d - 1 edits
            var k = x - y;
            var down = k == -d || (k != d && prev[k - 1 + (d - 1)] < prev[k + 1 + (d - 1)]);
            var prevK = down ? k + 1 : k - 1;
            var prevX = prev[prevK + (d - 1)];
            var prevY = prevX - prevK;
            var startX = down ? prevX : prevX + 1;
            while (x > startX)
            {
                result.Add((DiffOp.Same, a[x - 1]));
                x--;
                y--;
            }
            if (down)
                result.Add((DiffOp.Added, b[prevY]));
            else
                result.Add((DiffOp.Removed, a[prevX]));
            x = prevX;
            y = prevY;
        }
        while (x > 0 && y > 0)
        {
            result.Add((DiffOp.Same, a[x - 1]));
            x--;
            y--;
        }
        result.Reverse();
        return result;
    }

    private static List<DiffLine> Number(List<(DiffOp Op, string Text)> ops)
    {
        var result = new List<DiffLine>(ops.Count);
        int oldLine = 0, newLine = 0;
        foreach (var (op, text) in ops)
        {
            result.Add(op switch
            {
                DiffOp.Same => new DiffLine(op, text, ++oldLine, ++newLine),
                DiffOp.Removed => new DiffLine(op, text, ++oldLine, null),
                _ => new DiffLine(op, text, null, ++newLine),
            });
        }
        return result;
    }

    /// <summary>Groups a diff into hunks: each change plus up to <paramref name="context"/>
    /// unchanged lines around it, so a one-line edit in a long file shows a few lines,
    /// not the whole file.</summary>
    public static IReadOnlyList<IReadOnlyList<DiffLine>> Hunks(IReadOnlyList<DiffLine> diff, int context = 3)
    {
        var keep = new bool[diff.Count];
        for (var i = 0; i < diff.Count; i++)
        {
            if (diff[i].Op == DiffOp.Same)
                continue;
            for (var j = Math.Max(0, i - context); j <= Math.Min(diff.Count - 1, i + context); j++)
                keep[j] = true;
        }

        var hunks = new List<IReadOnlyList<DiffLine>>();
        List<DiffLine>? current = null;
        for (var i = 0; i < diff.Count; i++)
        {
            if (!keep[i])
            {
                current = null;
                continue;
            }
            if (current is null)
                hunks.Add(current = []);
            current.Add(diff[i]);
        }
        return hunks;
    }
}
