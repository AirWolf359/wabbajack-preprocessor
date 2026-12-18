using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4.Streams;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>
/// Reads Bethesda's .bsa archives (versions 103 to 105: Oblivion, Fallout 3/NV, Skyrim LE
/// and SE/VR). Only ever moves forward, so a BSA inside a download can be read straight
/// off the decompressor with no temporary file. Fallout 4's .ba2 is a different format
/// and is not supported.
/// </summary>
public static class BsaReader
{
    private const uint Magic = 0x00415342; // "BSA\0"
    private const uint HasFolderNames = 0x1, HasFileNames = 0x2, CompressedByDefault = 0x4, EmbedsNames = 0x100;
    private const uint InvertCompression = 0x40000000, SizeMask = 0x3FFFFFFF;

    private sealed record Entry(string Path, uint Size, uint Offset, bool Compressed);

    /// <summary>Passes each file named in <paramref name="wanted"/> (paths relative to the
    /// game's Data folder) to <paramref name="visit"/>, uncompressed. Names the BSA doesn't
    /// hold are skipped, and nothing past the last wanted file is read.</summary>
    /// <exception cref="InvalidDataException">Not a BSA this can read.</exception>
    public static void Visit(
        Stream stream, IReadOnlySet<string> wanted, CancellationToken ct, Action<string, byte[]> visit)
    {
        var source = new ForwardReader(stream, ct);
        var (entries, version, embedsNames) = ReadIndex(source);
        // Identical files can share one block of data, hence the grouping.
        foreach (var block in entries.Where(e => wanted.Contains(e.Path)).GroupBy(e => e.Offset).OrderBy(g => g.Key))
        {
            source.SkipTo(block.Key);
            var first = block.First();
            var content = Unpack(source.ReadBytes(first.Size), first.Compressed, embedsNames, version);
            foreach (var entry in block)
                visit(entry.Path, content);
        }
    }

    private static (List<Entry> Entries, uint Version, bool EmbedsNames) ReadIndex(ForwardReader source)
    {
        var header = source.ReadBytes(36);
        uint Field(int index) => BitConverter.ToUInt32(header, index * 4);
        var version = Field(1);
        if (Field(0) != Magic || version is < 103 or > 105)
            throw new InvalidDataException("Not a supported BSA archive.");
        var flags = Field(3);
        var folderCount = Field(4);
        var fileCount = Field(5);
        if ((flags & HasFolderNames) == 0 || (flags & HasFileNames) == 0)
            throw new InvalidDataException("The BSA archive has no file names.");

        source.SkipTo(Field(2));
        var counts = new List<uint>();
        for (var i = 0; i < folderCount; i++)
            counts.Add(BitConverter.ToUInt32(source.ReadBytes(version == 105 ? 24u : 16u), 8));

        var files = new List<(string Folder, uint Size, uint Offset)>();
        foreach (var count in counts)
        {
            var folder = Text(source.ReadBytes(source.ReadBytes(1)[0])).TrimEnd('\0');
            for (var i = 0; i < count; i++)
            {
                var record = source.ReadBytes(16);
                files.Add((folder, BitConverter.ToUInt32(record, 8), BitConverter.ToUInt32(record, 12)));
            }
        }
        var names = Text(source.ReadBytes(Field(7))).Split('\0');
        if (files.Count != fileCount || names.Length < files.Count)
            throw new InvalidDataException("The BSA archive's index is damaged.");

        var compressed = (flags & CompressedByDefault) != 0;
        return (files.Select((f, i) => new Entry(
                RelPaths.Normalize($"{f.Folder}\\{names[i]}"), f.Size & SizeMask, f.Offset,
                compressed ^ ((f.Size & InvertCompression) != 0))).ToList(),
            version, version >= 104 && (flags & EmbedsNames) != 0);
    }

    private static byte[] Unpack(byte[] block, bool compressed, bool embedsNames, uint version)
    {
        var start = embedsNames && block.Length > 0 ? 1 + block[0] : 0;
        if (start + (compressed ? 4 : 0) > block.Length)
            throw new InvalidDataException("The BSA archive is damaged.");
        if (!compressed)
            return block[start..];

        var size = BitConverter.ToUInt32(block, start);
        if (size == 0)
            return [];
        using var packed = new MemoryStream(block, start + 4, block.Length - start - 4);
        using Stream unpacker = version == 105
            ? LZ4Stream.Decode(packed)
            : new ZLibStream(packed, CompressionMode.Decompress);
        var content = new byte[size];
        unpacker.ReadExactly(content);
        return content;
    }

    private static string Text(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private sealed class ForwardReader(Stream stream, CancellationToken ct)
    {
        private const int Chunk = 1 << 20;
        private long _position;

        public byte[] ReadBytes(uint count)
        {
            ct.ThrowIfCancellationRequested();
            // Grown as data arrives, so a damaged size can't reserve gigabytes up front.
            using var result = new MemoryStream((int)Math.Min(count, Chunk));
            Copy(count, result);
            return result.ToArray();
        }

        public void SkipTo(long offset)
        {
            if (offset < _position)
                throw new InvalidDataException("The BSA archive's index is damaged.");
            Copy(offset - _position, null);
        }

        private void Copy(long count, Stream? target)
        {
            var buffer = new byte[Math.Min(count, Chunk)];
            while (count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
                if (read == 0)
                    throw new InvalidDataException("The BSA archive ends too early.");
                target?.Write(buffer, 0, read);
                count -= read;
                _position += read;
            }
        }
    }
}
