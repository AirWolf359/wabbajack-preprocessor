using System.Text.Json;

namespace WabbajackPreprocessor.Core.ChangedFiles;

/// <summary>
/// Changed files the author has marked as deliberate, so later scans stop flagging them.
/// A mark stores the file's fingerprint at the time: if the file changes again, the
/// mark no longer matches and the file is reported again. Stored in the app's own data,
/// never in the compiler settings file. Missing or corrupt store means no marks.
/// </summary>
public sealed class IntentionalChanges
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "WabbajackPreprocessor", "intentional-changes.json");

    private readonly string _path;

    // instance key -> source-relative path -> fingerprint
    private readonly Dictionary<string, Dictionary<string, string>> _marks;

    private IntentionalChanges(string path, Dictionary<string, Dictionary<string, string>> marks)
    {
        _path = path;
        _marks = marks;
    }

    public static IntentionalChanges Load(string? path = null)
    {
        path ??= DefaultPath;
        var marks = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(path))
                    is { } stored)
            {
                foreach (var (instance, files) in stored)
                    marks[instance] = new Dictionary<string, string>(files, RelPaths.Comparer);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // unreadable store: start with no marks
        }
        return new IntentionalChanges(path, marks);
    }

    /// <summary>Marks are per instance, so the same mod in two modlists is judged separately.</summary>
    public static string InstanceKey(string sourcePath) =>
        Path.GetFullPath(sourcePath).TrimEnd('\\', '/').ToLowerInvariant();

    public bool IsIntentional(string sourcePath, ChangedFile file) =>
        _marks.TryGetValue(InstanceKey(sourcePath), out var files)
        && files.TryGetValue(file.SourceRelativePath, out var hash)
        && hash == file.Hash;

    public void Mark(string sourcePath, ChangedFile file)
    {
        var key = InstanceKey(sourcePath);
        if (!_marks.TryGetValue(key, out var files))
            _marks[key] = files = new Dictionary<string, string>(RelPaths.Comparer);
        files[file.SourceRelativePath] = file.Hash;
    }

    public void Unmark(string sourcePath, ChangedFile file)
    {
        var key = InstanceKey(sourcePath);
        if (_marks.TryGetValue(key, out var files) && files.Remove(file.SourceRelativePath) && files.Count == 0)
            _marks.Remove(key);
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_marks, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, overwrite: true);
    }
}
