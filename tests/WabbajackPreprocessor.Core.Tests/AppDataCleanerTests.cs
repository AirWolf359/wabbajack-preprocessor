using WabbajackPreprocessor.Core.Cleanup;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.Tests;

public sealed class AppDataCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wjpp-clean-" + Guid.NewGuid().ToString("N"));
    private string Roaming => Path.Combine(_root, "roaming");
    private string Local => Path.Combine(_root, "local");
    private string Runtime => Path.Combine(_root, "runtime");
    private string Lists => Path.Combine(_root, "lists");
    private AppDataCleaner Cleaner => new(Roaming, Local, Runtime);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static string Write(string dir, string name, string text = "x")
    {
        var path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private void WriteAppData()
    {
        Write(Roaming, "preferences.json");
        Write(Roaming, "intentional-changes.json");
        Write(Local, "changed-files-cache.bin", "12345");
        Write(Local, "changed-files-cache.bin.tmp", "123");
        Write(Runtime, "build1\\native.dll", "1234");
    }

    [Fact]
    public void Nothing_Written_Means_Nothing_Found() =>
        Assert.Empty(Cleaner.Find([Path.Combine(Lists, "none.compiler_settings"), "", "bad\0path"]));

    [Fact]
    public void Removing_Everything_Leaves_No_Folders_Behind()
    {
        WriteAppData();
        var found = Cleaner.Find([]);

        Assert.Equal(
            [AppFileKind.Preferences, AppFileKind.IntentionalMarks, AppFileKind.ScanCache, AppFileKind.RuntimeFiles],
            found.Select(f => f.Kind));
        Assert.Equal(8, found[2].Size); // includes the interrupted save
        Assert.Equal(4, found[3].Size);

        Assert.All(Cleaner.Remove(found), r => Assert.Equal(RemovalOutcome.Removed, r.Outcome));
        Assert.False(Directory.Exists(Roaming));
        Assert.False(Directory.Exists(Local));
        Assert.False(Directory.Exists(Runtime));
        Assert.Empty(Cleaner.Find([]));
    }

    [Fact]
    public void Only_What_Was_Asked_For_Is_Removed()
    {
        WriteAppData();
        var stranger = Write(Local, "someone-elses.txt");
        Cleaner.Remove(Cleaner.Find([]).Where(f => f.Kind == AppFileKind.ScanCache));

        Assert.True(File.Exists(stranger));
        Assert.True(File.Exists(Path.Combine(Roaming, "preferences.json")));
        Assert.DoesNotContain(Cleaner.Find([]), f => f.Kind == AppFileKind.ScanCache);
    }

    [Fact]
    public void A_Build_In_Use_Is_Left_Whole()
    {
        Write(Runtime, "old\\a.dll");
        var other = Write(Runtime, "running\\a.dll");
        var locked = Write(Runtime, "running\\b.dll");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Assert.Single(Cleaner.Remove(Cleaner.Find([])));
            Assert.Equal(RemovalOutcome.InUse, result.Outcome);
        }
        Assert.False(Directory.Exists(Path.Combine(Runtime, "old")));
        Assert.True(File.Exists(other)); // not half-deleted
    }

    [Fact]
    public void A_Locked_File_Is_Reported_And_The_Rest_Still_Go()
    {
        WriteAppData();
        using var _ = new FileStream(Path.Combine(Roaming, "preferences.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var results = Cleaner.Remove(Cleaner.Find([]));

        var failed = Assert.Single(results, r => r.Outcome == RemovalOutcome.Failed);
        Assert.Equal(AppFileKind.Preferences, failed.File.Kind);
        Assert.NotNull(failed.Error);
        Assert.False(Directory.Exists(Local));
    }

    [Fact]
    public void Backups_Are_Recognized_By_The_Exact_Name_Save_Gives_Them()
    {
        var settings = Write(Lists, "My List.compiler_settings", "{}");
        var backup = CompilerSettingsFile.Save(settings, new CompilerSettings())!;
        var handMade = Write(Lists, "My List.compiler_settings.bak");
        var noted = Write(Lists, "My List.compiler_settings.20250101-120000.keep.bak");
        var otherList = Write(Lists, "Other.compiler_settings.20250101-120000.bak");

        // The same settings file named twice, with different casing, is one backup.
        var found = Assert.Single(Cleaner.Find([settings, settings.ToUpperInvariant()]));
        Assert.Equal(AppFileKind.SettingsBackup, found.Kind);
        Assert.Equal(backup, found.Path, ignoreCase: true);

        Cleaner.Remove([found]);
        Assert.False(File.Exists(backup));
        Assert.All(new[] { settings, handMade, noted, otherList }, f => Assert.True(File.Exists(f)));
    }
}
