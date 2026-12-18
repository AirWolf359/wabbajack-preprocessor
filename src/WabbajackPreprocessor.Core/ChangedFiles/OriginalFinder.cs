namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>The archive entry to show a changed file against.</summary>
/// <param name="Content">Null when the entry is missing or too large to show.</param>
/// <param name="HadAlternatives">The archive held other plausible originals, so this one
/// was picked for being the most similar.</param>
public sealed record OriginalFile(string EntryKey, byte[]? Content, bool HadAlternatives);

/// <summary>
/// Picks the archive entry a changed text file most likely started as. Installers offer
/// variants of a file, either under one name in several folders or under several names in
/// one folder (<c>Foo low.ini</c> installed as <c>Foo.ini</c>), and nothing records which
/// was chosen. The scan can only go by name; comparing with the wrong variant would show
/// differences the author never made.
/// </summary>
public static class OriginalFinder
{
    private const int MaxCandidates = 50;

    /// <summary>How alike a differently named entry must be to count as a variant, so a
    /// heavily edited file isn't paired with an unrelated neighbor.</summary>
    private const double MinRenamedSimilarity = 0.5;

    /// <param name="nameMatchKey">The entry the scan matched by name; kept on a tie.</param>
    public static OriginalFile Find(
        string archivePath, string nameMatchKey, string installedPath, byte[] current, long maxBytes,
        CancellationToken ct = default)
    {
        if (!TextDiff.LooksLikeText(current))
            return new(nameMatchKey, ArchiveContents.ReadEntry(archivePath, nameMatchKey, maxBytes, ct), false);

        var keys = Candidates(ArchiveContents.List(archivePath), nameMatchKey, installedPath, current.Length, maxBytes);
        var contents = ArchiveContents.ReadEntries(archivePath, keys, maxBytes, ct);
        var original = contents.GetValueOrDefault(nameMatchKey);
        if (original is null || !TextDiff.LooksLikeText(original))
            return new(nameMatchKey, original, false);

        var currentLines = CountLines(current);
        var bestKey = nameMatchKey;
        var bestContent = original;
        var bestScore = Similarity(CountLines(original), currentLines);
        var sameNameVariants = 0;
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            if (RelPaths.Comparer.Equals(key, nameMatchKey)
                || !contents.TryGetValue(key, out var content) || !TextDiff.LooksLikeText(content))
                continue;
            var sameName = SameFileName(key, nameMatchKey);
            if (sameName)
                sameNameVariants++;
            var score = Similarity(CountLines(content), currentLines);
            if (score <= bestScore || (!sameName && score < MinRenamedSimilarity))
                continue;
            (bestKey, bestContent, bestScore) = (key, content, score);
        }
        return new(bestKey, bestContent,
            sameNameVariants > 0 || !RelPaths.Comparer.Equals(bestKey, nameMatchKey));
    }

    /// <summary>Same-named entries that fit the installed path as well as the name match
    /// does, plus entries of the same type beside any of those.</summary>
    private static HashSet<string> Candidates(
        IReadOnlyList<ArchiveEntryInfo> entries, string nameMatchKey, string installedPath, long size, long maxBytes)
    {
        var fit = RelPaths.SharedTrailingSegments(nameMatchKey, installedPath);
        var folders = entries
            .Where(e => SameFileName(e.Key, nameMatchKey)
                        && RelPaths.SharedTrailingSegments(e.Key, installedPath) == fit)
            .Select(e => Folder(e.Key))
            .Append(Folder(nameMatchKey))
            .ToHashSet(RelPaths.Comparer);
        var extension = Path.GetExtension(nameMatchKey);
        var keys = entries
            .Where(e => e.Size <= maxBytes && folders.Contains(Folder(e.Key))
                        && RelPaths.Comparer.Equals(Path.GetExtension(e.Key), extension))
            .OrderByDescending(e => SameFileName(e.Key, nameMatchKey))
            .ThenBy(e => Math.Abs(e.Size - size))
            .Take(MaxCandidates)
            .Select(e => e.Key)
            .ToHashSet(RelPaths.Comparer);
        keys.Add(nameMatchKey);
        return keys;
    }

    private static string Folder(string key) => Path.GetDirectoryName(key) ?? "";

    private static bool SameFileName(string a, string b) =>
        RelPaths.Comparer.Equals(Path.GetFileName(a), Path.GetFileName(b));

    private static Dictionary<string, int> CountLines(byte[] data) =>
        TextDiff.SplitLines(TextDiff.Decode(data))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .GroupBy(l => l, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    /// <summary>The share of lines two texts have in common, 0 to 1.</summary>
    private static double Similarity(Dictionary<string, int> a, Dictionary<string, int> b)
    {
        var total = a.Values.Sum() + b.Values.Sum();
        var common = a.Sum(kv => Math.Min(kv.Value, b.GetValueOrDefault(kv.Key)));
        return total == 0 ? 1 : 2.0 * common / total;
    }
}
