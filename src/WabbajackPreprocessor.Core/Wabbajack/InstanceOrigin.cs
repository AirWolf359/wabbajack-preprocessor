using System.Text.Json;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.Core.Wabbajack;

/// <summary>Whether a folder is the instance a modlist is compiled from, or a copy
/// installed by Wabbajack. On an installed copy, files the author excluded with
/// <c>Ignore</c> were never installed, so every Ignore entry looks stale.</summary>
public enum InstanceOrigin
{
    /// <summary>No evidence either way; analyze normally.</summary>
    Unknown,
    /// <summary>Wabbajack has compiled from this settings file.</summary>
    Development,
    /// <summary>Wabbajack's records show it installed a modlist into this folder, and
    /// it has never compiled from it.</summary>
    WabbajackInstall,
    /// <summary>No Wabbajack records, but every Ignore entry is missing, the signature
    /// of an installed copy.</summary>
    LikelyInstall,
}

/// <summary>
/// Read-only view of the records Wabbajack keeps in
/// <c>%LOCALAPPDATA%\Wabbajack\saved_settings</c> (see docs/wabbajack-formats.md §1.1):
/// <c>compiler_settings_paths.json</c> lists settings files it has compiled from, and
/// each <c>install-settings-*.json</c> holds the <c>InstallLocation</c> of an install.
/// Missing or unreadable files yield empty lists; this never throws.
/// </summary>
public sealed class WabbajackRecords
{
    public IReadOnlyList<string> CompiledSettingsPaths { get; private init; } = [];
    public IReadOnlyList<string> InstallLocations { get; private init; } = [];

    public static string DefaultSavedSettingsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Wabbajack", "saved_settings");

    public static WabbajackRecords Load(string? savedSettingsDir = null)
    {
        var dir = savedSettingsDir ?? DefaultSavedSettingsDir;
        if (!Directory.Exists(dir))
            return new WabbajackRecords();

        var compiled = new List<string>();
        try
        {
            var path = Path.Combine(dir, "compiler_settings_paths.json");
            if (File.Exists(path))
                compiled.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable record: treat as absent
        }

        var installs = new List<string>();
        IEnumerable<string> installFiles;
        try
        {
            installFiles = Directory.EnumerateFiles(dir, "install-settings-*.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            installFiles = [];
        }
        foreach (var file in installFiles)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("InstallLocation", out var loc)
                    && loc.ValueKind == JsonValueKind.String
                    && loc.GetString() is { Length: > 0 } location)
                {
                    installs.Add(location);
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // skip one bad record, keep the rest
            }
        }

        return new WabbajackRecords { CompiledSettingsPaths = compiled, InstallLocations = installs };
    }

    /// <summary>Records built directly, for tests.</summary>
    public static WabbajackRecords From(IEnumerable<string> compiledSettingsPaths, IEnumerable<string> installLocations) =>
        new() { CompiledSettingsPaths = [.. compiledSettingsPaths], InstallLocations = [.. installLocations] };
}

public static class InstanceOriginDetector
{
    /// <summary>
    /// Decides whether <paramref name="sourcePath"/> is a development instance or an
    /// installed copy. Wabbajack's own records win; the Ignore heuristic is a fallback.
    /// </summary>
    public static InstanceOrigin Detect(
        string settingsFilePath, string sourcePath, CompilerSettings settings, WabbajackRecords records)
    {
        if (records.CompiledSettingsPaths.Any(p => SamePath(p, settingsFilePath)))
            return InstanceOrigin.Development;

        if (records.InstallLocations.Any(p => SamePath(p, sourcePath)))
            return InstanceOrigin.WabbajackInstall;

        // Two or more distinct Ignore entries, none of which exist. A real dev
        // instance keeps at least some of what it ignores.
        var ignore = settings.Ignore
            .Select(RelPaths.Normalize)
            .Where(e => e.Length > 0)
            .Distinct(RelPaths.Comparer)
            .ToList();
        if (ignore.Count >= 2 && ignore.All(e =>
            {
                var full = Path.Combine(sourcePath, e);
                return !File.Exists(full) && !Directory.Exists(full);
            }))
        {
            return InstanceOrigin.LikelyInstall;
        }

        return InstanceOrigin.Unknown;
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd('\\', '/'),
                Path.GetFullPath(b).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
