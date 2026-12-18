using WabbajackPreprocessor.Core.Analysis;
using WabbajackPreprocessor.Core.ChangedFiles;
using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.Tests;

public sealed class UnloadedBsaTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wjpp-unloaded-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Mod(string name, params string[] files)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "mods", name)).FullName;
        foreach (var file in files)
            File.WriteAllText(Path.Combine(dir, file), "x");
    }

    private void Profile(string name, string[] mods, string[] plugins, string[]? loadOrder = null, string? ini = null)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "profiles", name)).FullName;
        File.WriteAllLines(Path.Combine(dir, "modlist.txt"), mods);
        File.WriteAllLines(Path.Combine(dir, "plugins.txt"), ["# header", .. plugins]);
        if (loadOrder is not null)
            File.WriteAllLines(Path.Combine(dir, "loadorder.txt"), ["# header", .. loadOrder]);
        if (ini is not null)
            File.WriteAllText(Path.Combine(dir, "skyrim.ini"), ini);
    }

    private List<UnloadedBsa> Find(string[]? additional = null, string[]? ignore = null)
    {
        var settings = new CompilerSettings
        {
            Profile = "Main", AdditionalProfiles = [.. additional ?? []], Ignore = [.. ignore ?? []],
        };
        var instance = Mo2Instance.Load(_root);
        return UnloadedBsaFinder.Find(settings, instance, ProfileState.Compute(settings, instance));
    }

    [Fact]
    public void Lists_The_Selected_Profiles_Where_The_Plugin_Is_Off()
    {
        Mod("Dust", "Dust.esp", "Dust.bsa", "Dust - Textures.bsa");
        Profile("Main", ["+Dust"], ["*Other.esp", "dust.esp"]);
        Profile("On", ["+Dust"], ["*Dust.esp"]);
        Profile("ModOff", ["-Dust"], ["*Other.esp", "Dust.esp"]);
        Profile("Second", ["+Dust"], ["*Other.esp", "Dust.esp"]);
        Profile("NotCompiled", ["+Dust"], ["*Other.esp", "Dust.esp"]);

        var found = Assert.Single(Find(["On", "ModOff", "Second"]));

        Assert.Equal(("Dust", "Dust.esp"), (found.ModName, found.Plugin));
        Assert.Equal(["Dust - Textures.bsa", "Dust.bsa"], found.BsaNames);
        Assert.Equal(["Main", "Second"], found.Profiles);
        Assert.Empty(Find(ignore: ["mods\\Dust"]));
    }

    [Fact]
    public void Leaves_Alone_Bsas_That_Load_Some_Other_Way()
    {
        Mod("No plugin", "Music.bsa");
        Mod("Game master", "Dawnguard.esm", "Dawnguard.bsa"); // always on, so not in plugins.txt
        Mod("In ini", "Voices.esp", "Voices.bsa");
        Mod("No bsa", "Patch.esp");
        Mod("Two plugins", "Both.esm", "Both.esp", "Both.bsa");
        Profile("Main", ["+No plugin", "+Game master", "+In ini", "+No bsa", "+Two plugins"],
            ["*Both.esm", "Both.esp", "Voices.esp", "Patch.esp"],
            ini: "[Archive]\nsResourceArchiveList2=Skyrim - Patch.bsa, voices.bsa\n");
        Assert.Empty(Find());
    }

    [Fact]
    public void Reads_Older_Games_Plugin_Lists()
    {
        Mod("Off", "Off.esp", "Off.bsa");
        Mod("On", "On.esp", "On.bsa");
        Profile("Main", ["+Off", "+On"], ["Skyrim.esm", "On.esp"], loadOrder: ["Skyrim.esm", "On.esp", "Off.esp"]);
        Assert.Equal("Off.esp", Assert.Single(Find()).Plugin);
    }

    [Fact]
    public void A_Missing_Plugin_List_Reports_Nothing()
    {
        Mod("Dust", "Dust.esp", "Dust.bsa");
        Profile("Main", ["+Dust"], [], loadOrder: ["Dust.esp"]);
        File.Delete(Path.Combine(_root, "profiles", "Main", "plugins.txt"));
        Assert.Empty(Find());
    }
}
