namespace WabbajackPreprocessor.Core.Wabbajack;

/// <summary>
/// File-handling rules from Wabbajack's compilation stack (MO2Compiler.MakeStack, see
/// docs/wabbajack-formats.md §2.1). The stack is ordered and the first step that claims
/// a file wins, so where a rule sits relative to DirectMatch and IncludePatches matters.
/// </summary>
public static class WabbajackRules
{
    /// <summary>
    /// Extensions Wabbajack inlines with no tag needed: Consts.ConfigFileExtensions
    /// (IncludeAllConfigs) plus .txt (IncludeRegex(".*\.txt")). Note .toml is NOT in the set.
    /// </summary>
    public static readonly IReadOnlySet<string> AutoInlinedExtensions = new HashSet<string>(
        [".json", ".ini", ".yml", ".xml", ".yaml", ".compiler_settings", ".mo2_compiler_settings", ".txt"],
        StringComparer.OrdinalIgnoreCase);

    public static bool IsAutoInlined(string path) => AutoInlinedExtensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Files Wabbajack drops before it would patch them: the path filters at the top of
    /// the stack, and IgnoreExtension for .pyc/.log, which run right after
    /// DirectMatch/Include and so before IncludePatches. A changed file like this never
    /// ships unless an Include tag claims it first.
    /// </summary>
    public static bool IsDroppedBeforePatching(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".log", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".pyc", StringComparison.OrdinalIgnoreCase)
               || Contains(path, "temporary_logs")
               || Contains(path, "GPUCache")
               || Contains(path, "SSEEdit Cache");
    }

    /// <summary>
    /// Files Wabbajack drops if nothing earlier claimed them: these steps run after
    /// IncludePatches, so they only affect files with no same-named original to patch
    /// against.
    /// </summary>
    public static bool IsDroppedIfUnmatched(string path)
    {
        var ext = Path.GetExtension(path);
        var name = Path.GetFileName(path);
        return ext.Equals(".html", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".bin", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".cache", StringComparison.OrdinalIgnoreCase)
               || name.Equals("portable.txt", StringComparison.OrdinalIgnoreCase)
               || name.Equals(".refcache", StringComparison.OrdinalIgnoreCase)
               || name.Equals("HavokBehaviorPostProcess.exe", StringComparison.OrdinalIgnoreCase)
               || Contains(path, @"\Edit Scripts\Export\");
    }

    /// <summary>Substring match on the normalized path, with a leading separator so that
    /// a fragment like <c>\Edit Scripts\Export\</c> also matches at the very start.</summary>
    private static bool Contains(string path, string fragment) =>
        ("\\" + RelPaths.Normalize(path)).Contains(fragment, StringComparison.OrdinalIgnoreCase);
}
