using System.Text;

namespace WabbajackPreprocessor.Core.Mo2;

/// <summary>
/// Which plugins a profile has switched off. MO2 writes plugins.txt in one of two ways:
/// Skyrim SE/VR and Fallout 4 list every plugin and mark active ones with <c>*</c>; older
/// games list active plugins only, and loadorder.txt has the rest. The game's own masters
/// are always on and left out of the first kind, so a plugin named in neither file is
/// never called inactive.
/// </summary>
public static class PluginsFile
{
    public static IReadOnlySet<string> LoadInactive(string profileDir)
    {
        // MO2 writes plugins.txt in the system code page and loadorder.txt in UTF-8.
        var ansi = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;
        var plugins = ReadNames(Path.Combine(profileDir, "plugins.txt"), ansi);
        var inactive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (plugins.Count == 0)
            return inactive; // missing or empty: MO2 treats that as broken, so it says nothing

        if (plugins.Exists(p => p.StartsWith('*')))
        {
            inactive.UnionWith(plugins.Where(p => !p.StartsWith('*')));
            return inactive;
        }
        inactive.UnionWith(ReadNames(Path.Combine(profileDir, "loadorder.txt"), Encoding.UTF8));
        inactive.ExceptWith(plugins);
        return inactive;
    }

    private static List<string> ReadNames(string path, Encoding encoding) => !File.Exists(path) ? []
        : File.ReadAllLines(path, encoding)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l[0] != '#')
            .ToList();
}
