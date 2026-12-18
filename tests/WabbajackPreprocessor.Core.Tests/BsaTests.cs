using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4.Streams;
using WabbajackPreprocessor.Core.ChangedFiles;
using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.Tests;

public sealed class BsaTests : IDisposable
{
    private const string Texture = @"textures\effects\dust.dds";
    private const string Script = @"scripts\source\dust.psc";
    private static readonly Dictionary<string, string> BsaFiles = new()
    {
        [Texture] = "DDS dust dust dust dust dust",
        [@"textures\effects\dim.dds"] = "DDS dim",
        [Script] = "Scriptname Dust\nInt x = 1\n",
    };

    private readonly string _root = Directory.CreateTempSubdirectory("wjpp-bsa-").FullName;
    private string ModDir => Path.Combine(_root, "mods", "Dust");
    private string Archive => Path.Combine(_root, "downloads", "Dust-1.zip");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Writes a BSA the way the Creation Kit lays one out.</summary>
    private static byte[] MakeBsa(uint version, bool compressed, bool embedNames, Dictionary<string, string> files)
    {
        var folders = files.GroupBy(f => Path.GetDirectoryName(f.Key)!).ToList();
        var ordered = folders.SelectMany(g => g).ToList();
        var blocks = ordered.Select(f =>
        {
            var content = Encoding.UTF8.GetBytes(f.Value);
            using var block = new MemoryStream();
            if (embedNames)
            {
                block.WriteByte((byte)f.Key.Length);
                block.Write(Encoding.Latin1.GetBytes(f.Key));
            }
            if (!compressed)
            {
                block.Write(content);
                return block.ToArray();
            }
            block.Write(BitConverter.GetBytes((uint)content.Length));
            using (Stream packer = version == 105
                       ? LZ4Stream.Encode(block, leaveOpen: true)
                       : new ZLibStream(block, CompressionLevel.Optimal, leaveOpen: true))
                packer.Write(content);
            return block.ToArray();
        }).ToList();

        var names = string.Concat(ordered.Select(f => Path.GetFileName(f.Key) + "\0"));
        var recordSize = version == 105 ? 24 : 16;
        var dataStart = 36 + folders.Count * recordSize + folders.Sum(g => g.Key.Length + 2) + 16 * ordered.Count + names.Length;
        using var bsa = new MemoryStream();
        using var w = new BinaryWriter(bsa, Encoding.Latin1);
        w.Write("BSA\0"u8);
        w.Write(version);
        w.Write(36u);
        w.Write(3u | (compressed ? 4u : 0) | (embedNames ? 0x100u : 0));
        w.Write((uint)folders.Count);
        w.Write((uint)ordered.Count);
        w.Write((uint)folders.Sum(g => g.Key.Length + 1));
        w.Write((uint)names.Length);
        w.Write(0u);
        foreach (var folder in folders)
        {
            w.Write(0ul);
            w.Write((uint)folder.Count());
            w.Write(new byte[recordSize - 12]);
        }
        var index = 0;
        var offset = (uint)dataStart;
        foreach (var folder in folders)
        {
            w.Write((byte)(folder.Key.Length + 1));
            w.Write(Encoding.Latin1.GetBytes(folder.Key + "\0"));
            foreach (var _ in folder)
            {
                w.Write(0ul);
                w.Write((uint)blocks[index].Length);
                w.Write(offset);
                offset += (uint)blocks[index++].Length;
            }
        }
        w.Write(Encoding.Latin1.GetBytes(names));
        blocks.ForEach(w.Write);
        return bsa.ToArray();
    }

    /// <summary>Installs a mod whose download holds only a BSA and a plugin.</summary>
    private void Download(byte[] bsa)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Archive)!);
        using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("Data/Dust.bsa").Open())
                s.Write(bsa);
            using (var s = zip.CreateEntry("Data/Dust.esp").Open())
                s.Write("TES4"u8);
        }
        Write("meta.ini", "[General]\ninstallationFile=Dust-1.zip\n");
        var profile = Directory.CreateDirectory(Path.Combine(_root, "profiles", "Main")).FullName;
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "+Dust\n");
    }

    private void Write(string rel, string content)
    {
        var path = Path.Combine(ModDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private ChangedFilesReport Scan(ScanCache? cache = null) =>
        ChangedFilesScanner.Scan(new CompilerSettings { Profile = "Main" }, Mo2Instance.Load(_root), cache ?? new ScanCache());

    [Theory]
    [InlineData(103, false, false)]
    [InlineData(104, true, false)]
    [InlineData(104, true, true)]
    [InlineData(105, false, false)]
    [InlineData(105, true, false)]
    [InlineData(105, true, true)]
    public void Reads_Every_Bsa_Flavor(uint version, bool compressed, bool embedNames)
    {
        var found = new Dictionary<string, string>();
        var wanted = BsaFiles.Keys.Select(k => k.ToUpperInvariant()).Append("missing.txt").ToHashSet(RelPaths.Comparer);
        BsaReader.Visit(new MemoryStream(MakeBsa(version, compressed, embedNames, BsaFiles)), wanted, default,
            (path, content) => found[path] = Encoding.UTF8.GetString(content));
        Assert.Equal(BsaFiles.OrderBy(f => f.Key), found.OrderBy(f => f.Key));
    }

    [Fact]
    public void Unpacked_Files_Are_Reported_As_One_Unpacked_Bsa_And_Not_As_Changes()
    {
        Download(MakeBsa(105, true, false, BsaFiles));
        foreach (var (path, content) in BsaFiles)
            Write(path, content);
        var cache = new ScanCache();

        var report = Scan(cache);

        Assert.Empty(report.Changes);
        var expected = new UnpackedBsa("Dust", "Dust.bsa", 3, BsaInMod: false, MissingPlugin: "Dust.esp");
        Assert.Equal(expected, Assert.Single(report.UnpackedBsas));
        Assert.Equal(expected, Assert.Single(Scan(cache).UnpackedBsas)); // same answer from the cache
    }

    [Fact]
    public void Says_When_The_Bsa_And_Plugin_Are_Still_Installed()
    {
        var bsa = MakeBsa(105, true, false, BsaFiles);
        Download(bsa);
        Write("Dust.esp", "TES4");
        File.WriteAllBytes(Path.Combine(ModDir, "Dust.bsa"), bsa);
        Assert.Empty(Scan().UnpackedBsas); // a normal install

        Write(Texture, BsaFiles[Texture]);
        Assert.Equal(new UnpackedBsa("Dust", "Dust.bsa", 1, BsaInMod: true, MissingPlugin: null),
            Assert.Single(Scan().UnpackedBsas));
    }

    [Fact]
    public void A_File_Unpacked_And_Then_Edited_Is_Modified_And_Others_Are_Added()
    {
        Download(MakeBsa(105, true, false, BsaFiles));
        Write(Script, "Scriptname Dust\nInt x = 2\n");
        Write(@"textures\mine.dds", "DDS mine");

        var report = Scan();

        Assert.Empty(report.UnpackedBsas);
        var edited = Assert.Single(report.Changes, c => c.RelativePath == Script);
        Assert.Equal((FileChangeKind.Modified, ShippingFate.ShipsAsPatch), (edited.Kind, edited.Fate));
        Assert.Equal(BsaFiles[Script], Encoding.UTF8.GetString(
            ArchiveContents.ReadBsaFile(edited.ArchivePath!, edited.ArchiveBsaKey!, edited.ArchiveEntryKey!, 1000)!));
        var added = Assert.Single(report.Changes, c => c.RelativePath == @"textures\mine.dds");
        Assert.Equal((FileChangeKind.Added, ShippingFate.NeedsMatchOrTag), (added.Kind, added.Fate));
    }

    [Fact]
    public void A_Damaged_Bsa_Does_Not_Stop_The_Scan()
    {
        Download(MakeBsa(105, true, false, BsaFiles)[..80]);
        Write(Texture, BsaFiles[Texture]);
        var report = Scan();
        Assert.Empty(report.UnpackedBsas);
        Assert.Equal(FileChangeKind.Added, Assert.Single(report.Changes).Kind);
    }
}
