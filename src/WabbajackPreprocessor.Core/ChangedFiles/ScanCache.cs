using System.Collections.Concurrent;
using System.IO.Compression;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>
/// Remembers fingerprints between scans so only what changed is re-read. A mod file's
/// record is valid while its size and last-write time are unchanged, and an archive's
/// while the archive's are. Anything a mod rewrites gets a new last-write time, so it
/// is always rechecked. Thread-safe; records unused for <see cref="Retention"/> are
/// dropped on save. A missing or corrupt cache file simply means a slow first scan.
/// </summary>
public sealed class ScanCache
{
    private const string Magic = "WJPP-SCAN-CACHE";
    private const int FormatVersion = 1;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(60);

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WabbajackPreprocessor", "changed-files-cache.bin");

    private sealed class FileRecord
    {
        public long Size;
        public long WriteTicks;
        public string Hash = "";
        public long LastSeen;
    }

    private sealed class ArchiveRecord
    {
        public long Size;
        public long WriteTicks;
        public List<ArchiveEntryInfo>? Listing;
        public Dictionary<string, string> Hashes = new(RelPaths.Comparer);
        public long LastSeen;
    }

    private readonly ConcurrentDictionary<string, FileRecord> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ArchiveRecord> _archives = new(StringComparer.OrdinalIgnoreCase);

    public int FileCount => _files.Count;
    public int ArchiveCount => _archives.Count;

    // --- mod files ---

    public string? TryGetFileHash(string path, long size, long writeTicks)
    {
        if (!_files.TryGetValue(path, out var r))
            return null;
        lock (r)
        {
            if (r.Size != size || r.WriteTicks != writeTicks)
                return null;
            r.LastSeen = DateTime.UtcNow.Ticks;
            return r.Hash;
        }
    }

    public void SetFileHash(string path, long size, long writeTicks, string hash) =>
        _files[path] = new FileRecord { Size = size, WriteTicks = writeTicks, Hash = hash, LastSeen = DateTime.UtcNow.Ticks };

    // --- archives ---

    /// <summary>The record for this exact archive version; a changed archive starts fresh.</summary>
    private ArchiveRecord Current(string path, long size, long writeTicks)
    {
        var record = _archives.AddOrUpdate(path,
            _ => new ArchiveRecord { Size = size, WriteTicks = writeTicks },
            (_, existing) => existing.Size == size && existing.WriteTicks == writeTicks
                ? existing
                : new ArchiveRecord { Size = size, WriteTicks = writeTicks });
        lock (record)
            record.LastSeen = DateTime.UtcNow.Ticks;
        return record;
    }

    public IReadOnlyList<ArchiveEntryInfo>? TryGetListing(string path, long size, long writeTicks)
    {
        var record = Current(path, size, writeTicks);
        lock (record)
            return record.Listing;
    }

    public void SetListing(string path, long size, long writeTicks, IReadOnlyList<ArchiveEntryInfo> listing)
    {
        var record = Current(path, size, writeTicks);
        lock (record)
            record.Listing = [.. listing];
    }

    /// <summary>Cached fingerprints for whichever of <paramref name="keys"/> are known.</summary>
    public Dictionary<string, string> GetEntryHashes(string path, long size, long writeTicks, IEnumerable<string> keys)
    {
        var record = Current(path, size, writeTicks);
        var found = new Dictionary<string, string>(RelPaths.Comparer);
        lock (record)
        {
            foreach (var key in keys)
                if (record.Hashes.TryGetValue(key, out var hash))
                    found[key] = hash;
        }
        return found;
    }

    public void AddEntryHashes(string path, long size, long writeTicks, IReadOnlyDictionary<string, string> hashes)
    {
        var record = Current(path, size, writeTicks);
        lock (record)
        {
            foreach (var (key, hash) in hashes)
                record.Hashes[key] = hash;
        }
    }

    // --- persistence ---

    public static ScanCache Load(string? path = null)
    {
        path ??= DefaultPath;
        var cache = new ScanCache();
        if (!File.Exists(path))
            return cache;
        try
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            // BinaryReader reads string lengths a byte at a time; straight off a GZipStream
            // that made loading a 30 MB cache take ~20 s. Buffer in between.
            using var buffered = new BufferedStream(gzip, 1 << 16);
            using var r = new BinaryReader(buffered);
            if (r.ReadString() != Magic || r.ReadInt32() != FormatVersion)
                return new ScanCache();

            var fileCount = r.ReadInt32();
            for (var i = 0; i < fileCount; i++)
            {
                var p = r.ReadString();
                cache._files[p] = new FileRecord
                {
                    Size = r.ReadInt64(), WriteTicks = r.ReadInt64(), Hash = r.ReadString(), LastSeen = r.ReadInt64(),
                };
            }

            var archiveCount = r.ReadInt32();
            for (var i = 0; i < archiveCount; i++)
            {
                var p = r.ReadString();
                var record = new ArchiveRecord { Size = r.ReadInt64(), WriteTicks = r.ReadInt64(), LastSeen = r.ReadInt64() };
                var listingCount = r.ReadInt32();
                if (listingCount >= 0)
                {
                    record.Listing = new List<ArchiveEntryInfo>(listingCount);
                    for (var j = 0; j < listingCount; j++)
                        record.Listing.Add(new ArchiveEntryInfo(r.ReadString(), r.ReadInt64()));
                }
                var hashCount = r.ReadInt32();
                for (var j = 0; j < hashCount; j++)
                    record.Hashes[r.ReadString()] = r.ReadString();
                cache._archives[p] = record;
            }
            return cache;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException
                                     or UnauthorizedAccessException or FormatException)
        {
            return new ScanCache(); // unreadable cache: start over
        }
    }

    /// <summary>Writes the cache atomically (temp file, then replace), dropping records
    /// not used within <see cref="Retention"/>.</summary>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var cutoff = (DateTime.UtcNow - Retention).Ticks;
        var files = _files.Where(kv => kv.Value.LastSeen >= cutoff).ToList();
        var archives = _archives.Where(kv => kv.Value.LastSeen >= cutoff).ToList();

        var temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var buffered = new BufferedStream(gzip, 1 << 16))
        using (var w = new BinaryWriter(buffered))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(files.Count);
            foreach (var (p, r) in files)
            {
                lock (r)
                {
                    w.Write(p); w.Write(r.Size); w.Write(r.WriteTicks); w.Write(r.Hash); w.Write(r.LastSeen);
                }
            }
            w.Write(archives.Count);
            foreach (var (p, r) in archives)
            {
                lock (r)
                {
                    w.Write(p); w.Write(r.Size); w.Write(r.WriteTicks); w.Write(r.LastSeen);
                    w.Write(r.Listing?.Count ?? -1);
                    foreach (var e in r.Listing ?? [])
                    {
                        w.Write(e.Key); w.Write(e.Size);
                    }
                    w.Write(r.Hashes.Count);
                    foreach (var (k, h) in r.Hashes)
                    {
                        w.Write(k); w.Write(h);
                    }
                }
            }
        }
        File.Move(temp, path, overwrite: true);
    }
}
