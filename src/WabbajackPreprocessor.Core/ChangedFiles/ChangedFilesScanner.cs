using System.Collections.Concurrent;
using System.Diagnostics;
using WabbajackPreprocessor.Core.Analysis;
using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;
using WabbajackPreprocessor.Core.Wabbajack;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>
/// Finds files in compiled mods that are missing from, or differ from, the archive(s)
/// each mod was installed from. Typical cause: a mod rewrites its own config file when
/// a setting changes, and Wabbajack then ships the author's personal settings.
///
/// Matching is by file name, because installers (FOMOD) move files: an archive's
/// <c>00 Core\meshes\x.nif</c> installs as <c>meshes\x.nif</c>. An archive often holds
/// several variants of a file for the user to pick from, and nothing records which was
/// picked, so a file is unchanged if it equals any of them. Installers can also rename
/// files, so one with no same-named, same-sized entry is compared with every entry of
/// its size. Unchanged can only be proven by content: installed files carry their
/// install time, not the archive's timestamps, so equal size alone proves nothing.
/// </summary>
public static class ChangedFilesScanner
{
    private sealed record ArchiveData(string Path, long Size, long WriteTicks, IReadOnlyList<ArchiveEntryInfo> Entries);

    /// <summary>State shared by the workers of one scan.</summary>
    private sealed class Run
    {
        private readonly ConcurrentDictionary<object, ScanActivity> _active = new();
        private readonly ConcurrentDictionary<string, object> _archiveLocks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Held while reading an archive: mods installed from the same archive
        /// would otherwise each decompress it, side by side.</summary>
        public object LockFor(string archivePath) => _archiveLocks.GetOrAdd(archivePath, _ => new object());

        public void SetActive(object token, string name, long done, long total) =>
            _active[token] = new ScanActivity(name, done, total);

        public void ClearActive(object token) => _active.TryRemove(token, out _);

        public IReadOnlyList<ScanActivity> Active =>
            _active.Values.OrderByDescending(a => a.BytesTotal - a.BytesDone).ToList();
    }

    private sealed record Candidate(int ArchiveIndex, ArchiveEntryInfo Entry);

    /// <summary>Scans the instance as it is on disk now. <paramref name="instance"/> only
    /// says where it is: it may have been loaded long ago, and a mod updated in MO2 since
    /// then would be compared with the archive of the version it replaced.</summary>
    public static ChangedFilesReport Scan(
        CompilerSettings settings, Mo2Instance instance, ScanCache cache,
        IProgress<ScanProgress>? progress = null, CancellationToken ct = default, int? maxParallelism = null)
    {
        var started = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        instance = instance.Reload();
        var profiles = ProfileState.Compute(settings, instance);
        var byIds = instance.Downloads
            .Where(d => !string.IsNullOrWhiteSpace(d.ModId) && !string.IsNullOrWhiteSpace(d.FileId))
            .ToLookup(d => (d.ModId!.Trim(), d.FileId!.Trim()));
        var byModId = instance.Downloads
            .Where(d => IsRealNexusId(d.ModId))
            .ToLookup(d => d.ModId!.Trim());

        var work = new List<(ModFolder Mod, List<string> Archives)>();
        var withoutArchive = new List<string>();
        foreach (var mod in instance.Mods)
        {
            if (!profiles.IsCompiled(mod, settings))
                continue;
            var archives = ResolveArchives(mod, instance, byIds, byModId);
            if (archives.Count == 0)
                withoutArchive.Add(mod.Name);
            else
                work.Add((mod, archives));
        }

        var changes = new ConcurrentBag<ChangedFile>();
        var problems = new ConcurrentDictionary<string, ScanProblem>(StringComparer.OrdinalIgnoreCase);
        var filesChecked = 0;
        var done = 0;
        var run = new Run();
        void Report() => progress?.Report(new ScanProgress(Volatile.Read(ref done), work.Count, run.Active));
        Report();

        // Largest archives first, handed out one mod at a time. A multi-gigabyte solid
        // archive takes minutes on one core whatever we do; starting it early lets
        // everything else run alongside instead of leaving it, and any small mods queued
        // on the same worker, until the end.
        var queue = work.OrderByDescending(w => w.Archives.Sum(a => new FileInfo(a).Length)).ToList();
        using var timer = progress is null ? null
            : new Timer(_ => Report(), null, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5));

        Parallel.ForEach(Partitioner.Create(queue, EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions
            {
                CancellationToken = ct,
                MaxDegreeOfParallelism = maxParallelism ?? Math.Clamp(Environment.ProcessorCount / 2, 2, 6),
            },
            item =>
            {
                var checkedHere = ScanMod(settings, instance, cache, run, item.Mod, item.Archives, changes, problems, ct);
                Interlocked.Add(ref filesChecked, checkedHere);
                Interlocked.Increment(ref done);
            });
        Report();

        return new ChangedFilesReport
        {
            ScannedAt = started,
            Duration = stopwatch.Elapsed,
            ModsChecked = work.Count,
            ModsWithoutArchive = withoutArchive.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            FilesChecked = filesChecked,
            Changes = changes
                .OrderBy(c => c.ModName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Problems = problems.Values.OrderBy(p => p.Subject, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    /// <summary>
    /// The archives a mod's files came from: meta.ini's installationFile, archives listed
    /// under [installedFiles], and every other download of the same Nexus mod. The last
    /// matters because MO2 records only the most recent install: a folder built by merging
    /// a main file with optional files or patches of the same mod names just one of them.
    /// Measured on a real 1,675-mod list, leaving them out misreported ~800 files as added.
    /// </summary>
    public static List<string> ResolveArchives(
        ModFolder mod, Mo2Instance instance, ILookup<(string, string), DownloadArchive> downloadsByIds,
        ILookup<string, DownloadArchive>? downloadsByModId = null)
    {
        var result = new List<string>();
        void Add(string path)
        {
            if (File.Exists(path) && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
                result.Add(path);
        }

        var installationFile = mod.InstallationFile?.Trim();
        if (!string.IsNullOrEmpty(installationFile))
        {
            if (Path.IsPathRooted(installationFile))
                Add(installationFile);
            else
            {
                Add(Path.Combine(instance.DownloadsPath, installationFile));
                Add(Path.Combine(instance.DownloadsPath, Path.GetFileName(installationFile)));
            }
        }
        foreach (var (modId, fileId) in mod.InstalledFiles)
            foreach (var download in downloadsByIds[(modId.Trim(), fileId.Trim())])
                Add(Path.Combine(instance.DownloadsPath, download.FileName));

        // Only once the mod is tied to at least one exact archive: a bare Nexus ID on a
        // hand-made folder doesn't make it an installed mod.
        if (result.Count > 0 && downloadsByModId is not null && IsRealNexusId(mod.NexusModId))
            foreach (var download in downloadsByModId[mod.NexusModId!.Trim()])
                Add(Path.Combine(instance.DownloadsPath, download.FileName));
        return result;
    }

    private static bool IsRealNexusId(string? id) =>
        id?.Trim() is { Length: > 0 } t && t != "0" && t != "-1";

    /// <summary>MO2 hides a file by renaming it <c>x.ext.mohidden</c>; it still came
    /// from the archive under its original name.</summary>
    private const string HiddenSuffix = ".mohidden";

    private static string ArchiveName(string fileName) =>
        fileName.EndsWith(HiddenSuffix, StringComparison.OrdinalIgnoreCase) && fileName.Length > HiddenSuffix.Length
            ? fileName[..^HiddenSuffix.Length]
            : fileName;

    /// <returns>The number of files compared.</returns>
    private static int ScanMod(
        CompilerSettings settings, Mo2Instance instance, ScanCache cache, Run run, ModFolder mod, List<string> archivePaths,
        ConcurrentBag<ChangedFile> changes, ConcurrentDictionary<string, ScanProblem> problems, CancellationToken ct)
    {
        // 1. Archive listings (headers only; cached).
        var archives = new List<ArchiveData>();
        foreach (var path in archivePaths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(path);
                var ticks = info.LastWriteTimeUtc.Ticks;
                var listing = cache.TryGetListing(path, info.Length, ticks);
                if (listing is null)
                {
                    listing = ArchiveContents.List(path);
                    cache.SetListing(path, info.Length, ticks, listing);
                }
                archives.Add(new ArchiveData(path, info.Length, ticks, listing));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                problems.TryAdd(path, new ScanProblem(ScanProblemKind.ArchiveUnreadable, Path.GetFileName(path), e.Message));
                return 0; // can't judge this mod's files without all of its archives
            }
        }

        var byName = new Dictionary<string, List<Candidate>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < archives.Count; i++)
        {
            foreach (var entry in archives[i].Entries)
            {
                if (!byName.TryGetValue(entry.FileName, out var list))
                    byName[entry.FileName] = list = [];
                list.Add(new Candidate(i, entry));
            }
        }
        var bySize = archives.SelectMany((a, i) => a.Entries.Select(e => new Candidate(i, e)))
            .ToLookup(c => c.Entry.Size);

        // 2. Classify each file as cheaply as possible.
        var modDir = Path.Combine(instance.SourcePath, "mods", mod.Name);
        var pending = new List<(string Full, string Rel, FileInfo Info, FileChangeKind KindIfDifferent,
            Candidate? Original, List<Candidate> SameSize)>();
        var verdicts = new List<(string Full, string Rel, FileInfo Info, FileChangeKind Kind, Candidate? Original)>();
        var count = 0;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(modDir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0,
            }).ToList();
        }
        catch (DirectoryNotFoundException)
        {
            return 0;
        }

        foreach (var full in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = RelPaths.Normalize(Path.GetRelativePath(modDir, full));
            if (RelPaths.Comparer.Equals(rel, "meta.ini"))
                continue; // written by MO2, not part of the mod
            if (RelPaths.IsCoveredBy($"mods\\{mod.Name}\\{rel}", settings.Ignore))
                continue; // never compiled
            count++;

            var info = new FileInfo(full);
            var nameInArchive = ArchiveName(info.Name);
            var relInArchive = rel[..^info.Name.Length] + nameInArchive;

            // The likeliest original, shown if the file turns out to differ: the entry
            // sharing most of the installed path, then the one closest in size.
            byName.TryGetValue(nameInArchive, out var sameName);
            var original = sameName?
                .OrderByDescending(c => SharedTrailingSegments(c.Entry.Key, relInArchive))
                .ThenBy(c => Math.Abs(c.Entry.Size - info.Length))
                .First();
            var kind = original is null ? FileChangeKind.Added : FileChangeKind.Modified;

            var sameSize = sameName?.Where(c => c.Entry.Size == info.Length).ToList() ?? [];
            if (sameSize.Count == 0)
                sameSize = bySize[info.Length].ToList();
            if (sameSize.Count == 0)
                verdicts.Add((full, rel, info, kind, original));
            else
                pending.Add((full, rel, info, kind, original, sameSize));
        }

        // 3. Same size: compare fingerprints, decompressing only what the cache lacks.
        if (pending.Count > 0)
        {
            var entryHashes = new Dictionary<(int, string), string>();
            try
            {
                for (var i = 0; i < archives.Count; i++)
                {
                    var keys = pending.SelectMany(p => p.SameSize)
                        .Where(c => c.ArchiveIndex == i)
                        .Select(c => c.Entry.Key)
                        .ToHashSet(RelPaths.Comparer);
                    if (keys.Count == 0)
                        continue;
                    var a = archives[i];
                    lock (run.LockFor(a.Path))
                    {
                        var known = cache.GetEntryHashes(a.Path, a.Size, a.WriteTicks, keys);
                        var missing = keys.Where(k => !known.ContainsKey(k)).ToHashSet(RelPaths.Comparer);
                        if (missing.Count > 0)
                        {
                            var name = Path.GetFileName(a.Path);
                            try
                            {
                                var fresh = ArchiveContents.HashEntries(a.Path, missing, ct,
                                    (k, h) => cache.AddEntryHash(a.Path, a.Size, a.WriteTicks, k, h),
                                    (read, total) => run.SetActive(a, name, read, total));
                                foreach (var (k, h) in fresh)
                                    known[k] = h;
                            }
                            finally
                            {
                                run.ClearActive(a);
                            }
                        }
                        foreach (var (k, h) in known)
                            entryHashes[(i, k)] = h;
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var name = archives.Count == 1 ? Path.GetFileName(archives[0].Path) : mod.Name;
                problems.TryAdd(mod.Name, new ScanProblem(ScanProblemKind.ArchiveUnreadable, name, e.Message));
                return count;
            }

            var bytesDone = 0L;
            var bytesTotal = pending.Sum(p => p.Info.Length);
            foreach (var (full, rel, info, kind, original, sameSize) in pending)
            {
                run.SetActive(pending, mod.Name, bytesDone, bytesTotal);
                string hash;
                try
                {
                    hash = FileHash(cache, full, info, ct);
                }
                catch
                {
                    run.ClearActive(pending);
                    throw;
                }
                bytesDone += info.Length;
                var match = sameSize.Any(c =>
                    entryHashes.TryGetValue((c.ArchiveIndex, c.Entry.Key), out var h) && h == hash);
                if (!match)
                    verdicts.Add((full, rel, info, kind, original));
            }
            run.ClearActive(pending);
        }

        // 4. Report what Wabbajack would actually ship.
        foreach (var (full, rel, info, kind, original) in verdicts)
        {
            var fate = Fate($"mods\\{mod.Name}\\{rel}", kind, settings);
            if (fate is null)
                continue; // Wabbajack drops it, so it cannot leak
            changes.Add(new ChangedFile(mod.Name, rel, kind, fate.Value, info.Length, FileHash(cache, full, info, ct))
            {
                ArchivePath = original is null ? null : archives[original.ArchiveIndex].Path,
                ArchiveEntryKey = original?.Entry.Key,
            });
        }
        return count;
    }

    /// <summary>Wabbajack's handling of a changed file, or null if it drops the file.
    /// Follows the order of MO2Compiler.MakeStack (docs/wabbajack-formats.md §2.1).</summary>
    public static ShippingFate? Fate(string sourceRelativePath, FileChangeKind kind, CompilerSettings settings)
    {
        if (RelPaths.IsCoveredBy(sourceRelativePath, settings.Include))
            return ShippingFate.ShipsAsIs; // IncludeTaggedFiles(Include) runs right after DirectMatch
        if (WabbajackRules.IsDroppedBeforePatching(sourceRelativePath))
            return null;
        if (kind == FileChangeKind.Modified)
            return ShippingFate.ShipsAsPatch; // IncludePatches: same-named original exists
        if (WabbajackRules.IsDroppedIfUnmatched(sourceRelativePath))
            return null;
        if (WabbajackRules.IsAutoInlined(sourceRelativePath)
            || RelPaths.IsCoveredBy(sourceRelativePath, settings.NoMatchInclude))
            return ShippingFate.ShipsAsIs;
        return ShippingFate.NeedsMatchOrTag;
    }

    private static string FileHash(ScanCache cache, string full, FileInfo info, CancellationToken ct)
    {
        var ticks = info.LastWriteTimeUtc.Ticks;
        var cached = cache.TryGetFileHash(full, info.Length, ticks);
        if (cached is not null)
            return cached;
        var hash = ContentHash.ComputeFile(full, ct);
        cache.SetFileHash(full, info.Length, ticks, hash);
        return hash;
    }

    /// <summary>How many path segments two paths have in common, counted from the end:
    /// <c>00 Core\meshes\x.nif</c> and <c>meshes\x.nif</c> share two.</summary>
    private static int SharedTrailingSegments(string a, string b)
    {
        var x = RelPaths.Split(a);
        var y = RelPaths.Split(b);
        var n = 0;
        while (n < x.Length && n < y.Length && RelPaths.Comparer.Equals(x[^(n + 1)], y[^(n + 1)]))
            n++;
        return n;
    }
}
