using WabbajackPreprocessor.Core.Analysis;
using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>A mod whose BSA the game won't load in some profiles, because the plugin that
/// loads it is installed but switched off there.</summary>
/// <param name="Plugin">File name of the plugin.</param>
/// <param name="Profiles">Selected profiles that enable the mod but not the plugin.</param>
public sealed record UnloadedBsa(
    string ModName, string Plugin, IReadOnlyList<string> BsaNames, IReadOnlyList<string> Profiles);

/// <summary>
/// The game loads <c>X.bsa</c> and <c>X - Textures.bsa</c> only while the plugin <c>X</c> is
/// active. MO2 leaves a plugin off when reinstalling a mod adds it, which silently loses the
/// BSA's files. A BSA with no plugin of its own is left alone: those are meant to be loaded
/// some other way.
/// </summary>
public static class UnloadedBsaFinder
{
    private static readonly string[] Suffixes = [" - Textures", " - Main"];

    public static List<UnloadedBsa> Find(CompilerSettings settings, Mo2Instance instance, ProfileState profiles)
    {
        var states = profiles.ProfilesUsed.Select(name =>
        {
            var dir = Path.Combine(instance.SourcePath, "profiles", name);
            return (Name: name,
                Inactive: PluginsFile.LoadInactive(dir),
                EnabledMods: instance.Profiles[name].Where(e => e.WabbajackEnabled)
                    .Select(e => e.Name).ToHashSet(RelPaths.Comparer),
                Ini: ReadInis(dir));
        }).ToList();

        var result = new List<UnloadedBsa>();
        foreach (var mod in instance.Mods.Where(m => profiles.IsCompiled(m, settings)))
        {
            var files = RootFiles(Path.Combine(instance.SourcePath, "mods", mod.Name))
                .Where(f => !RelPaths.IsCoveredBy($"{mod.RelativePath}\\{f}", settings.Ignore))
                .ToList();
            var bsas = files.Where(f => HasExtension(f, ".bsa", ".ba2")).ToLookup(PluginStem, StringComparer.OrdinalIgnoreCase);
            foreach (var group in bsas)
            {
                var plugins = files.Where(f => HasExtension(f, ".esp", ".esm", ".esl")
                    && group.Key.Equals(Path.GetFileNameWithoutExtension(f), StringComparison.OrdinalIgnoreCase)).ToList();
                if (plugins.Count == 0)
                    continue;
                var off = states
                    .Where(s => s.EnabledMods.Contains(mod.Name)
                        && plugins.TrueForAll(s.Inactive.Contains)
                        // The INI's archive lists load a BSA without any plugin.
                        && !group.All(b => s.Ini.Contains(b, StringComparison.OrdinalIgnoreCase)))
                    .Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
                if (off.Count > 0)
                    result.Add(new UnloadedBsa(mod.Name, plugins[0],
                        group.Order(StringComparer.OrdinalIgnoreCase).ToList(), off));
            }
        }
        return result
            .OrderBy(u => u.ModName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Plugin, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The name, without extension, of the plugin that loads a BSA.</summary>
    internal static string PluginStem(string bsaName)
    {
        var stem = Path.GetFileNameWithoutExtension(bsaName);
        var suffix = Array.Find(Suffixes, s => stem.EndsWith(s, StringComparison.OrdinalIgnoreCase));
        return suffix is null ? stem : stem[..^suffix.Length];
    }

    private static bool HasExtension(string name, params string[] extensions) =>
        extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>File names directly in a mod folder; the game sees plugins and BSAs nowhere else.</summary>
    private static List<string> RootFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir).Select(f => Path.GetFileName(f)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string ReadInis(string profileDir)
    {
        try
        {
            return string.Join('\n', Directory.EnumerateFiles(profileDir, "*.ini").Select(File.ReadAllText));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
