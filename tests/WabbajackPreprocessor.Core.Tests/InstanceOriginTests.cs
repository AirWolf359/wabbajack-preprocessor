using WabbajackPreprocessor.Core.Settings;
using WabbajackPreprocessor.Core.Wabbajack;

namespace WabbajackPreprocessor.Core.Tests;

public sealed class InstanceOriginTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wjpp-origin-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string MakeInstance(string name, params string[] existing)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        foreach (var rel in existing)
            Directory.CreateDirectory(Path.Combine(dir, rel));
        return dir;
    }

    private static CompilerSettings WithIgnore(params string[] ignore) => new() { Ignore = [.. ignore] };

    [Fact]
    public void Records_Parse_Compiled_Paths_And_Install_Locations_Tolerating_Junk()
    {
        var saved = Path.Combine(_root, "saved_settings");
        Directory.CreateDirectory(saved);
        File.WriteAllText(Path.Combine(saved, "compiler_settings_paths.json"),
            """["D:\\Dev\\List\\List.compiler_settings"]""");
        File.WriteAllText(Path.Combine(saved, "install-settings-aaaa.json"),
            """{ "ModListLocation": "x.wabbajack", "InstallLocation": "C:\\Installs\\List", "Metadata": null }""");
        File.WriteAllText(Path.Combine(saved, "install-settings-bbbb.json"), "{ not json");
        File.WriteAllText(Path.Combine(saved, "install-settings-cccc.json"), """{ "InstallLocation": null }""");

        var records = WabbajackRecords.Load(saved);

        Assert.Equal(["D:\\Dev\\List\\List.compiler_settings"], records.CompiledSettingsPaths);
        Assert.Equal(["C:\\Installs\\List"], records.InstallLocations);
    }

    [Fact]
    public void Records_Missing_Directory_Yields_Empty()
    {
        var records = WabbajackRecords.Load(Path.Combine(_root, "does-not-exist"));
        Assert.Empty(records.CompiledSettingsPaths);
        Assert.Empty(records.InstallLocations);
    }

    [Fact]
    public void Recorded_Install_Is_Detected_Ignoring_Case_And_Trailing_Separator()
    {
        var source = MakeInstance("Installed");
        var settingsFile = Path.Combine(source, "List.compiler_settings");
        var records = WabbajackRecords.From([], [source.ToUpperInvariant() + "\\"]);

        Assert.Equal(InstanceOrigin.WabbajackInstall,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore(), records));
    }

    [Fact]
    public void Compiled_From_Wins_Over_Install_Record()
    {
        // e.g. a test install the author later compiled from on purpose
        var source = MakeInstance("Both");
        var settingsFile = Path.Combine(source, "List.compiler_settings");
        var records = WabbajackRecords.From([settingsFile], [source]);

        Assert.Equal(InstanceOrigin.Development,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore("a", "b"), records));
    }

    [Fact]
    public void Heuristic_Flags_All_Ignore_Entries_Missing()
    {
        var source = MakeInstance("NoRecords");
        var settingsFile = Path.Combine(source, "List.compiler_settings");
        var none = WabbajackRecords.From([], []);

        Assert.Equal(InstanceOrigin.LikelyInstall,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore("tools\\Gone", "mods\\AlsoGone"), none));
    }

    [Fact]
    public void Heuristic_Does_Not_Fire_When_Any_Ignore_Entry_Exists_Or_Too_Few()
    {
        var source = MakeInstance("Dev", "tools\\Kept");
        var settingsFile = Path.Combine(source, "List.compiler_settings");
        var none = WabbajackRecords.From([], []);

        Assert.Equal(InstanceOrigin.Unknown,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore("tools\\Kept", "mods\\Gone"), none));
        Assert.Equal(InstanceOrigin.Unknown,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore("mods\\Gone"), none));
        // the same entry twice counts once
        Assert.Equal(InstanceOrigin.Unknown,
            InstanceOriginDetector.Detect(settingsFile, source, WithIgnore("mods\\Gone", "mods\\gone"), none));
    }
}
