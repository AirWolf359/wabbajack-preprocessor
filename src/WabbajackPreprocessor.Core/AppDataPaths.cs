namespace WabbajackPreprocessor.Core;

/// <summary>
/// Every fixed location this app writes to. Anything new the app stores belongs here,
/// in <see cref="Cleanup.AppDataCleaner"/> and in the README's "Files this app writes"
/// table, so that removing the app can leave nothing behind.
/// </summary>
public static class AppDataPaths
{
    private const string FolderName = "WabbajackPreprocessor";

    public const string PreferencesFileName = "preferences.json";
    public const string IntentionalChangesFileName = "intentional-changes.json";
    public const string ScanCacheFileName = "changed-files-cache.bin";

    /// <summary>%APPDATA%\WabbajackPreprocessor: preferences and intentional marks.</summary>
    public static string RoamingDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);

    /// <summary>%LOCALAPPDATA%\WabbajackPreprocessor: the scan cache.</summary>
    public static string LocalDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);

    /// <summary>
    /// Where .NET unpacks the single-file release's native libraries at startup: one
    /// subfolder per released build, under a folder named after the exe. The app never
    /// writes here itself, but running it does.
    /// </summary>
    public static string RuntimeDir
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR");
            var root = string.IsNullOrWhiteSpace(configured) ? Path.Combine(Path.GetTempPath(), ".net") : configured;
            return Path.Combine(root, "WabbajackPreprocessor.App");
        }
    }
}
