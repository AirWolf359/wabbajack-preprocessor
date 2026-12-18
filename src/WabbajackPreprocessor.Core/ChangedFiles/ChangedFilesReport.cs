namespace WabbajackPreprocessor.Core.ChangedFiles;

public enum FileChangeKind
{
    /// <summary>A file with the same name exists in the mod's archive, with different contents.</summary>
    Modified,
    /// <summary>No file with this name exists in the mod's archive.</summary>
    Added,
}

/// <summary>What Wabbajack will do with a changed file when compiling
/// (docs/wabbajack-formats.md §2.1). Files Wabbajack drops are left out of the report.</summary>
public enum ShippingFate
{
    /// <summary>Stored as a binary patch against the archive's original; the changed
    /// version reaches every user (IncludePatches).</summary>
    ShipsAsPatch,
    /// <summary>Embedded whole in the modlist: a config or .txt file, or covered by an
    /// Include / NoMatchInclude tag. The changed version reaches every user.</summary>
    ShipsAsIs,
    /// <summary>Not in any of the mod's archives and nothing claims it: Wabbajack ships it
    /// only if it happens to match a file in another download; otherwise compilation
    /// stops with a missing-file error.</summary>
    NeedsMatchOrTag,
}

/// <summary>A file in a compiled mod that is missing from, or differs from, the mod's
/// own download archive(s).</summary>
/// <param name="RelativePath">Path inside the mod folder, backslash-separated.</param>
/// <param name="Hash">Fingerprint of the file as it is now (for intentional-change marks).</param>
public sealed record ChangedFile(
    string ModName,
    string RelativePath,
    FileChangeKind Kind,
    ShippingFate Fate,
    long Size,
    string Hash)
{
    /// <summary>For <see cref="FileChangeKind.Modified"/>: the archive holding the
    /// original, and the original's entry path inside it (for showing differences).</summary>
    public string? ArchivePath { get; init; }
    public string? ArchiveEntryKey { get; init; }

    /// <summary>Set when the original is inside a BSA in the archive: the BSA's entry path.
    /// <see cref="ArchiveEntryKey"/> is then the path inside that BSA.</summary>
    public string? ArchiveBsaKey { get; init; }

    /// <summary>Path relative to the instance root, e.g. <c>mods\X\SKSE\Plugins\x.ini</c>.</summary>
    public string SourceRelativePath => $"mods\\{ModName}\\{RelativePath}";
}

/// <summary>A mod holding loose files identical to ones in a BSA in its archive: someone
/// unpacked the BSA. Loose files beat those in any BSA, whatever the load order. Not a
/// changed file: Wabbajack looks inside BSAs, so it matches them to the download.</summary>
/// <param name="BsaName">File name of the BSA in the mod's archive.</param>
/// <param name="FileCount">Loose files identical to the BSA's copy.</param>
/// <param name="BsaInMod">The BSA itself is (also) in the mod folder.</param>
/// <param name="MissingPlugin">The plugin that loads the BSA, when the archive has it and
/// the mod folder doesn't.</param>
public sealed record UnpackedBsa(
    string ModName, string BsaName, int FileCount, bool BsaInMod, string? MissingPlugin);

public enum ScanProblemKind
{
    /// <summary>An archive could not be opened or read (Subject = archive file name,
    /// Detail = error message); the mods installed from it were not checked.</summary>
    ArchiveUnreadable,
}

public sealed record ScanProblem(ScanProblemKind Kind, string Subject, string? Detail = null);

public sealed class ChangedFilesReport
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required TimeSpan Duration { get; init; }

    /// <summary>Compiled mods whose files were compared against their archives.</summary>
    public required int ModsChecked { get; init; }

    /// <summary>Names of compiled mods skipped because no exact source archive could be
    /// found, sorted. Their config files still ship, so the author should check them.</summary>
    public required IReadOnlyList<string> ModsWithoutArchive { get; init; }

    public required int FilesChecked { get; init; }
    public required IReadOnlyList<ChangedFile> Changes { get; init; }
    public required IReadOnlyList<UnpackedBsa> UnpackedBsas { get; init; }
    public required IReadOnlyList<UnloadedBsa> UnloadedBsas { get; init; }
    public required IReadOnlyList<ScanProblem> Problems { get; init; }
}

/// <summary>One large read in progress: an archive being decompressed, or a mod's files
/// being fingerprinted.</summary>
/// <param name="Name">Archive file name, or mod name.</param>
public sealed record ScanActivity(string Name, long BytesDone, long BytesTotal);

/// <param name="Active">What is being read right now, most remaining work first. A single
/// multi-gigabyte archive can take many minutes, during which no mod finishes.</param>
public sealed record ScanProgress(int ModsDone, int ModsTotal, IReadOnlyList<ScanActivity> Active);
