using System.Buffers;
using System.Security.Cryptography;
using SharpCompress.Archives;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>One file inside a download archive. <see cref="Key"/> is the entry path,
/// normalized to backslashes.</summary>
public sealed record ArchiveEntryInfo(string Key, long Size)
{
    public string FileName => RelPaths.Split(Key) is { Length: > 0 } parts ? parts[^1] : Key;
}

/// <summary>Content fingerprints: the first 16 bytes of SHA-256, as hex. Used only to
/// test two same-sized files for equality, where 128 bits is far beyond enough.</summary>
public static class ContentHash
{
    public static string Compute(Stream stream, CancellationToken ct, Action<long>? onBytes = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
                onBytes?.Invoke(read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return Convert.ToHexString(sha.GetHashAndReset(), 0, 16);
    }

    public static string ComputeFile(string path, CancellationToken ct, Action<long>? onBytes = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1, FileOptions.SequentialScan);
        return Compute(stream, ct, onBytes);
    }
}

/// <summary>Reads download archives (.7z, .zip, .rar and others SharpCompress supports).</summary>
public static class ArchiveContents
{
    static ArchiveContents()
    {
        // SharpCompress caps decompression dictionaries at 64 MiB by default, as a guard
        // against hostile archives. These are the user's own mod downloads (trusted input),
        // and real ones exceed that: 7-Zip's Ultra preset alone uses 64 MiB plus headers.
        // The cap is only a ceiling; memory is allocated per archive as it needs.
        const long limit = 1L << 30; // 1 GiB
        SharpCompress.Common.DictionarySizeLimits.Lzma = Math.Max(SharpCompress.Common.DictionarySizeLimits.Lzma, limit);
        SharpCompress.Common.DictionarySizeLimits.Lzma2 = Math.Max(SharpCompress.Common.DictionarySizeLimits.Lzma2, limit);
        SharpCompress.Common.DictionarySizeLimits.Rar4 = Math.Max(SharpCompress.Common.DictionarySizeLimits.Rar4, limit);
        SharpCompress.Common.DictionarySizeLimits.Rar5 = Math.Max(SharpCompress.Common.DictionarySizeLimits.Rar5, limit);
    }

    /// <summary>Lists the archive's files from its headers, without decompressing them.</summary>
    public static IReadOnlyList<ArchiveEntryInfo> List(string archivePath)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        return archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key))
            .Select(e => new ArchiveEntryInfo(RelPaths.Normalize(e.Key!), e.Size))
            .Where(e => e.Key.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Fingerprints the entries named in <paramref name="keys"/>. Solid archives (common
    /// for .7z) can only be decompressed front to back, so they are read in one
    /// sequential pass; other archives open just the entries needed.
    /// </summary>
    /// <param name="onHashed">Called with each entry's key and fingerprint as soon as it is
    /// known, so a cancelled read keeps what it finished.</param>
    /// <param name="onProgress">Called with uncompressed bytes read so far and in total.</param>
    public static Dictionary<string, string> HashEntries(
        string archivePath, IReadOnlySet<string> keys, CancellationToken ct,
        Action<string, string>? onHashed = null, Action<long, long>? onProgress = null)
    {
        var result = new Dictionary<string, string>(RelPaths.Comparer);
        if (keys.Count == 0)
            return result;

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        // Reaching an entry in a solid archive means decompressing everything before it,
        // so there every entry counts towards the work, wanted or not.
        var solid = archive.IsSolid;
        var total = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key)
                        && (solid || keys.Contains(RelPaths.Normalize(e.Key))))
            .Sum(e => e.Size);
        var done = 0L;
        void Advance(long bytes)
        {
            done += bytes;
            onProgress?.Invoke(done, total);
        }
        void Hash(string key, Stream stream)
        {
            var hash = ContentHash.Compute(stream, ct, Advance);
            result[key] = hash;
            onHashed?.Invoke(key, hash);
        }

        if (!solid)
        {
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key))
                    continue;
                var key = RelPaths.Normalize(entry.Key);
                if (!keys.Contains(key) || result.ContainsKey(key))
                    continue;
                using var stream = entry.OpenEntryStream();
                Hash(key, stream);
                if (result.Count == keys.Count)
                    break;
            }
            return result;
        }

        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key))
                continue;
            var key = RelPaths.Normalize(entry.Key);
            if (!keys.Contains(key) || result.ContainsKey(key))
            {
                Advance(entry.Size); // decompressed by the next MoveToNextEntry
                continue;
            }
            using var stream = reader.OpenEntryStream();
            Hash(key, stream);
            if (result.Count == keys.Count)
                break;
        }
        return result;
    }

    /// <summary>Reads one entry's bytes, for showing differences. Returns null when the
    /// entry is missing or larger than <paramref name="maxBytes"/>.</summary>
    public static byte[]? ReadEntry(string archivePath, string key, long maxBytes, CancellationToken ct = default)
    {
        var target = RelPaths.Normalize(key);
        return ReadEntries(archivePath, new HashSet<string>(RelPaths.Comparer) { target }, maxBytes, ct)
            .GetValueOrDefault(target);
    }

    /// <summary>Reads several entries' bytes in one pass, leaving out any that are missing
    /// or larger than <paramref name="maxBytes"/>.</summary>
    public static Dictionary<string, byte[]> ReadEntries(
        string archivePath, IReadOnlySet<string> keys, long maxBytes, CancellationToken ct = default)
    {
        var result = new Dictionary<string, byte[]>(RelPaths.Comparer);
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        // Known up front, so a solid archive needn't be decompressed past the last one.
        var wanted = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key) && e.Size <= maxBytes)
            .Select(e => RelPaths.Normalize(e.Key!))
            .Where(keys.Contains)
            .ToHashSet(RelPaths.Comparer);
        if (wanted.Count == 0)
            return result;

        if (!archive.IsSolid)
        {
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key) || entry.Size > maxBytes)
                    continue;
                var key = RelPaths.Normalize(entry.Key);
                if (!wanted.Remove(key))
                    continue;
                using var stream = entry.OpenEntryStream();
                result[key] = ReadAll(stream, entry.Size, ct);
            }
            return result;
        }

        using var reader = archive.ExtractAllEntries();
        while (wanted.Count > 0 && reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key) || entry.Size > maxBytes)
                continue;
            var key = RelPaths.Normalize(entry.Key);
            if (!wanted.Remove(key))
                continue;
            using var stream = reader.OpenEntryStream();
            result[key] = ReadAll(stream, entry.Size, ct);
        }
        return result;
    }

    /// <summary>Fingerprints the files named in <paramref name="paths"/> inside each BSA
    /// named in <paramref name="bsaKeys"/>, as (BSA, path) pairs. Files a BSA doesn't hold
    /// are left out, as is everything in a BSA that can't be parsed.</summary>
    public static Dictionary<(string Bsa, string Path), string> HashBsaFiles(
        string archivePath, IReadOnlySet<string> bsaKeys, IReadOnlySet<string> paths, CancellationToken ct,
        Action<long, long>? onProgress = null)
    {
        var result = new Dictionary<(string, string), string>();
        VisitBsas(archivePath, bsaKeys, paths, ct, (bsa, path, content) =>
        {
            using var stream = new MemoryStream(content);
            result[(bsa, path)] = ContentHash.Compute(stream, ct);
        }, onProgress);
        return result;
    }

    /// <summary>Reads one file out of a BSA inside the archive, for showing differences.
    /// Null when missing or larger than <paramref name="maxBytes"/>.</summary>
    public static byte[]? ReadBsaFile(
        string archivePath, string bsaKey, string path, long maxBytes, CancellationToken ct = default)
    {
        byte[]? result = null;
        VisitBsas(archivePath, new HashSet<string>(RelPaths.Comparer) { bsaKey },
            new HashSet<string>(RelPaths.Comparer) { path }, ct, (_, _, content) => result = content);
        return result?.Length > maxBytes ? null : result;
    }

    private static void VisitBsas(
        string archivePath, IReadOnlySet<string> bsaKeys, IReadOnlySet<string> paths, CancellationToken ct,
        Action<string, string, byte[]> visit, Action<long, long>? onProgress = null)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var solid = archive.IsSolid;
        var files = archive.Entries.Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key)).ToList();
        var wanted = files.Select(e => RelPaths.Normalize(e.Key!)).Where(bsaKeys.Contains).ToHashSet(RelPaths.Comparer);
        var total = files.Where(e => solid || wanted.Contains(RelPaths.Normalize(e.Key!))).Sum(e => e.Size);
        var done = 0L;

        void VisitBsa(string key, Stream stream)
        {
            try
            {
                BsaReader.Visit(stream, paths, ct, (path, content) => visit(key, path, content));
            }
            catch (InvalidDataException)
            {
                // not a BSA we can read: its files just stay unexplained
            }
        }

        if (!solid)
        {
            foreach (var entry in files)
            {
                ct.ThrowIfCancellationRequested();
                var key = RelPaths.Normalize(entry.Key!);
                if (!wanted.Remove(key))
                    continue;
                using (var stream = entry.OpenEntryStream())
                    VisitBsa(key, stream);
                onProgress?.Invoke(done += entry.Size, total);
            }
            return;
        }

        using var reader = archive.ExtractAllEntries();
        while (wanted.Count > 0 && reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key))
                continue;
            var key = RelPaths.Normalize(reader.Entry.Key);
            if (wanted.Remove(key))
            {
                using var stream = reader.OpenEntryStream();
                VisitBsa(key, stream);
                stream.CopyTo(Stream.Null); // the next entry starts where this one ends
            }
            onProgress?.Invoke(done += reader.Entry.Size, total);
        }
    }

    private static byte[] ReadAll(Stream stream, long size, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream(size is > 0 and < int.MaxValue ? (int)size : 0);
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
