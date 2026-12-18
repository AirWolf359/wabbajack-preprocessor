using System.Text.RegularExpressions;

namespace WabbajackPreprocessor.Core.Cleanup;

public enum AppFileKind
{
    Preferences,
    IntentionalMarks,
    ScanCache,
    /// <summary>The folder of native libraries .NET unpacks at startup.</summary>
    RuntimeFiles,
    /// <summary>A <c>.bak</c> copy of a settings file, made by Apply changes.</summary>
    SettingsBackup,
}

/// <summary>Something this app left on disk. <see cref="Path"/> is a folder for
/// <see cref="AppFileKind.RuntimeFiles"/> and a file for everything else.</summary>
public sealed record AppFile(AppFileKind Kind, string Path, long Size);

public enum RemovalOutcome
{
    Removed,
    /// <summary>Left in place because a running program has files in it open.</summary>
    InUse,
    Failed,
}

public sealed record RemovalResult(AppFile File, RemovalOutcome Outcome, string? Error = null);

/// <summary>
/// Finds and deletes the files this app has written. Outside the runtime folder it
/// deletes only files it recognizes by exact name, and a folder only once it is empty,
/// so anything else someone put there survives.
/// </summary>
public sealed class AppDataCleaner(string roamingDir, string localDir, string runtimeDir)
{
    private const string TempSuffix = ".tmp"; // left by a save that was interrupted

    public static AppDataCleaner Default { get; } =
        new(AppDataPaths.RoamingDir, AppDataPaths.LocalDir, AppDataPaths.RuntimeDir);

    /// <param name="settingsPaths">Settings files to look for backups of. The app keeps no
    /// list of the files it has changed, so the caller supplies the ones it knows.</param>
    public List<AppFile> Find(IEnumerable<string> settingsPaths)
    {
        var found = new List<AppFile>();
        AddFile(AppFileKind.Preferences, Path.Combine(roamingDir, AppDataPaths.PreferencesFileName));
        AddFile(AppFileKind.IntentionalMarks, Path.Combine(roamingDir, AppDataPaths.IntentionalChangesFileName));
        AddFile(AppFileKind.ScanCache, Path.Combine(localDir, AppDataPaths.ScanCacheFileName));
        if (Directory.Exists(runtimeDir))
            found.Add(new AppFile(AppFileKind.RuntimeFiles, runtimeDir, FilesIn(runtimeDir).Sum(LengthOf)));
        foreach (var backup in settingsPaths.SelectMany(FindBackups).Distinct(StringComparer.OrdinalIgnoreCase))
            found.Add(new AppFile(AppFileKind.SettingsBackup, backup, LengthOf(backup)));
        return found;

        void AddFile(AppFileKind kind, string path)
        {
            if (File.Exists(path) || File.Exists(path + TempSuffix))
                found.Add(new AppFile(kind, path, LengthOf(path) + LengthOf(path + TempSuffix)));
        }
    }

    /// <summary>Backups named exactly as <see cref="Settings.CompilerSettingsFile.Save"/>
    /// names them; other <c>.bak</c> files are not ours.</summary>
    private static List<string> FindBackups(string settingsPath)
    {
        try
        {
            var full = Path.GetFullPath(settingsPath);
            var dir = Path.GetDirectoryName(full);
            if (dir is null || !Directory.Exists(dir))
                return [];
            var name = new Regex($@"^{Regex.Escape(Path.GetFileName(full))}\.[0-9]{{8}}-[0-9]{{6}}\.bak$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return Directory.EnumerateFiles(dir, "*.bak")
                .Where(f => name.IsMatch(Path.GetFileName(f)))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return []; // an unusable or unreachable path has no backups we can offer
        }
    }

    public List<RemovalResult> Remove(IEnumerable<AppFile> files)
    {
        var results = new List<RemovalResult>();
        foreach (var file in files)
        {
            try
            {
                var outcome = file.Kind == AppFileKind.RuntimeFiles ? RemoveRuntimeFiles(file.Path) : RemoveFile(file);
                results.Add(new RemovalResult(file, outcome));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                results.Add(new RemovalResult(file, RemovalOutcome.Failed, e.Message));
            }
        }
        return results;
    }

    private static RemovalOutcome RemoveFile(AppFile file)
    {
        if (File.Exists(file.Path)) // File.Delete throws if the folder is already gone
            File.Delete(file.Path);
        if (file.Kind != AppFileKind.SettingsBackup)
        {
            if (File.Exists(file.Path + TempSuffix))
                File.Delete(file.Path + TempSuffix);
            DeleteIfEmpty(Path.GetDirectoryName(file.Path)!);
        }
        return RemovalOutcome.Removed;
    }

    /// <summary>Deletes each unpacked build that isn't running. The copy doing the
    /// cleaning is normally in use, so its folder has to wait until the app closes.</summary>
    private static RemovalOutcome RemoveRuntimeFiles(string dir)
    {
        if (!Directory.Exists(dir))
            return RemovalOutcome.Removed;
        var inUse = false;
        foreach (var build in Directory.GetDirectories(dir))
        {
            // Checked first: deleting until a locked file stops us would leave a running
            // copy with some of its libraries missing.
            if (FilesIn(build).Any(IsInUse))
                inUse = true;
            else
                Directory.Delete(build, recursive: true);
        }
        DeleteIfEmpty(dir);
        return inUse ? RemovalOutcome.InUse : RemovalOutcome.Removed;
    }

    private static void DeleteIfEmpty(string dir)
    {
        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            Directory.Delete(dir);
    }

    private static bool IsInUse(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // Windows refuses write access to a loaded library
        }
    }

    private static List<string> FilesIn(string dir) =>
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
        }).ToList();

    private static long LengthOf(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length : 0;
    }
}
