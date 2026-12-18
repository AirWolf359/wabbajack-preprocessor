using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.Analysis;

/// <summary>
/// Which mods the selected profiles enable, following Wabbajack's rules: a mod counts as
/// enabled if any selected profile's modlist.txt has it as '+' (separators count as
/// enabled). Shared by the analyzer and the Changed files scan so both agree on exactly
/// which mods are compiled.
/// </summary>
public sealed class ProfileState
{
    public required IReadOnlyList<string> ProfilesUsed { get; init; }

    /// <summary>Profile names from the settings that have no modlist.txt on disk.</summary>
    public required IReadOnlyList<string> MissingProfiles { get; init; }

    public required IReadOnlySet<string> EnabledMods { get; init; }

    /// <summary>For each mod listed as disabled somewhere, the profiles that disable it.</summary>
    public required IReadOnlyDictionary<string, List<string>> DisabledIn { get; init; }

    public static ProfileState Compute(CompilerSettings settings, Mo2Instance instance)
    {
        var used = new List<string>();
        var missing = new List<string>();
        foreach (var profile in settings.AllProfiles)
        {
            if (instance.Profiles.ContainsKey(profile))
                used.Add(profile);
            else
                missing.Add(profile);
        }

        var enabled = new HashSet<string>(RelPaths.Comparer);
        var disabledIn = new Dictionary<string, List<string>>(RelPaths.Comparer);
        foreach (var profile in used)
        {
            foreach (var entry in instance.Profiles[profile])
            {
                if (entry.Kind == ModlistEntryKind.Foreign)
                    continue;
                if (entry.WabbajackEnabled)
                    enabled.Add(entry.Name);
                else
                    (disabledIn.TryGetValue(entry.Name, out var list)
                        ? list
                        : disabledIn[entry.Name] = []).Add(profile);
            }
        }

        return new ProfileState { ProfilesUsed = used, MissingProfiles = missing, EnabledMods = enabled, DisabledIn = disabledIn };
    }

    /// <summary>True when Wabbajack will compile the mod's files: enabled in a selected
    /// profile or tagged AlwaysEnabled, and not excluded by an Ignore entry.</summary>
    public bool IsCompiled(ModFolder mod, CompilerSettings settings) =>
        !mod.IsSeparator
        && (EnabledMods.Contains(mod.Name) || RelPaths.IsCoveredBy(mod.RelativePath, settings.AlwaysEnabled))
        && !RelPaths.IsCoveredBy(mod.RelativePath, settings.Ignore);
}
