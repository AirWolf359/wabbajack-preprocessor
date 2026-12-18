using System.Text;
using WabbajackPreprocessor.Core.ChangedFiles;

namespace WabbajackPreprocessor.Core.Tests;

public class TextDiffTests
{
    private static string Render(IReadOnlyList<DiffLine> diff) =>
        string.Join("|", diff.Select(l => (l.Op switch { DiffOp.Same => " ", DiffOp.Removed => "-", _ => "+" }) + l.Text));

    [Fact]
    public void Identical_Texts_Have_No_Changes_Even_With_Different_Line_Endings()
    {
        var diff = TextDiff.Compute("[General]\r\nTheme=Default\r\n", "[General]\nTheme=Default\n");
        Assert.All(diff, l => Assert.Equal(DiffOp.Same, l.Op));
        Assert.Equal(2, diff.Count);
    }

    [Fact]
    public void Changed_Line_Is_Removed_Then_Added_With_Line_Numbers()
    {
        var diff = TextDiff.Compute("[General]\nTheme=Default\nShowIcons=1\n", "[General]\nTheme=Nordic\nShowIcons=1\n");
        Assert.Equal(" [General]|-Theme=Default|+Theme=Nordic| ShowIcons=1", Render(diff));
        Assert.Equal(new DiffLine(DiffOp.Removed, "Theme=Default", 2, null), diff[1]);
        Assert.Equal(new DiffLine(DiffOp.Added, "Theme=Nordic", null, 2), diff[2]);
        Assert.Equal(new DiffLine(DiffOp.Same, "ShowIcons=1", 3, 3), diff[3]);
    }

    [Fact]
    public void Insert_At_Start_And_Delete_At_End()
    {
        Assert.Equal("+new| a| b|-c", Render(TextDiff.Compute("a\nb\nc", "new\na\nb")));
    }

    [Fact]
    public void Empty_Inputs()
    {
        Assert.Empty(TextDiff.Compute("", ""));
        Assert.Equal("+x", Render(TextDiff.Compute("", "x\n")));
        Assert.Equal("-x", Render(TextDiff.Compute("x\n", "")));
    }

    [Fact]
    public void Over_Budget_Falls_Back_To_Remove_All_Add_All()
    {
        var diff = TextDiff.Compute(["a", "b", "c"], ["x", "y", "z"], maxEdits: 2);
        Assert.Equal("-a|-b|-c|+x|+y|+z", Render(diff));
    }

    [Fact]
    public void Random_Diffs_Reconstruct_Both_Sides_And_Are_Minimal()
    {
        var rng = new Random(12345);
        for (var trial = 0; trial < 400; trial++)
        {
            var a = Enumerable.Range(0, rng.Next(0, 14)).Select(_ => ((char)('a' + rng.Next(4))).ToString()).ToArray();
            var b = Enumerable.Range(0, rng.Next(0, 14)).Select(_ => ((char)('a' + rng.Next(4))).ToString()).ToArray();
            var diff = TextDiff.Compute(a, b);

            Assert.Equal(a, diff.Where(l => l.Op != DiffOp.Added).Select(l => l.Text));
            Assert.Equal(b, diff.Where(l => l.Op != DiffOp.Removed).Select(l => l.Text));
            var edits = diff.Count(l => l.Op != DiffOp.Same);
            Assert.Equal(a.Length + b.Length - 2 * Lcs(a, b), edits);
        }
    }

    private static int Lcs(string[] a, string[] b)
    {
        var t = new int[a.Length + 1, b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                t[i, j] = a[i - 1] == b[j - 1] ? t[i - 1, j - 1] + 1 : Math.Max(t[i - 1, j], t[i, j - 1]);
        return t[a.Length, b.Length];
    }

    [Fact]
    public void Hunks_Keep_Only_Context_Around_Changes()
    {
        var oldLines = Enumerable.Range(1, 20).Select(i => $"line{i}").ToArray();
        var newLines = oldLines.ToArray();
        newLines[1] = "changed2";
        newLines[17] = "changed18";

        var hunks = TextDiff.Hunks(TextDiff.Compute(oldLines, newLines), context: 2);

        Assert.Equal(2, hunks.Count);
        Assert.Equal(1, hunks[0][0].OldLine);   // line2's hunk starts at line1 (only 1 line above)
        Assert.Equal(20, hunks[1][^1].OldLine); // line18's hunk ends at line20
        Assert.All(hunks, h => Assert.Equal(2, h.Count(l => l.Op != DiffOp.Same)));
    }

    [Fact]
    public void Text_Detection_And_Bom_Aware_Decoding()
    {
        Assert.True(TextDiff.LooksLikeText("Theme=Nordic"u8));
        Assert.False(TextDiff.LooksLikeText([0x44, 0x44, 0x53, 0x20, 0x00, 0x01]));
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Größe=1")).ToArray();
        Assert.True(TextDiff.LooksLikeText(utf16)); // has NUL bytes, but the BOM says text
        Assert.Equal("Größe=1", TextDiff.Decode(utf16));
        Assert.Equal("Größe=1", TextDiff.Decode(Encoding.UTF8.GetBytes("Größe=1")));
    }
}
