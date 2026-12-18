using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WabbajackPreprocessor.App.Localization;
using WabbajackPreprocessor.Core.Cleanup;
using WabbajackPreprocessor.Core.Wabbajack;

namespace WabbajackPreprocessor.App.ViewModels;

/// <summary>
/// The Remove app data window: lists everything the app has written to this computer
/// and deletes what the user leaves ticked.
/// </summary>
public partial class RemoveDataViewModel : ObservableObject
{
    private readonly AppDataCleaner _cleaner = AppDataCleaner.Default;
    private readonly string? _openSettingsPath;
    private readonly Action<AppFileKind> _onRemoved;

    /// <param name="openSettingsPath">The settings file open in the main window, if any.</param>
    /// <param name="onRemoved">Called for each kind removed, so the running app drops its
    /// in-memory copy instead of writing it back later.</param>
    public RemoveDataViewModel(string? openSettingsPath, Action<AppFileKind> onRemoved)
    {
        _openSettingsPath = openSettingsPath;
        _onRemoved = onRemoved;
    }

    public ObservableCollection<AppFileItem> Items { get; } = [];

    /// <summary>What happened, or that there is nothing to remove. Announced politely.</summary>
    [ObservableProperty] private string _message = "";

    /// <summary>A removal has run: show how to finish, and offer to close the app.</summary>
    [ObservableProperty] private bool _hasRemoved;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _isBusy;

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            await RefreshAsync();
            if (Items.Count == 0)
                Message = L.Get("RemoveDataNothing");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshAsync()
    {
        // Off the UI thread: a settings file Wabbajack remembers may be on a slow or
        // disconnected network drive.
        var files = await Task.Run(() =>
        {
            var settingsPaths = WabbajackRecords.Load().CompiledSettingsPaths.ToList();
            if (!string.IsNullOrWhiteSpace(_openSettingsPath))
                settingsPaths.Insert(0, _openSettingsPath);
            return _cleaner.Find(settingsPaths);
        });
        Items.Clear();
        foreach (var file in files)
            Items.Add(new AppFileItem(file, RemoveCommand.NotifyCanExecuteChanged));
    }

    private bool CanRemove() => !IsBusy && Items.Any(i => i.IsSelected);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        IsBusy = true;
        try
        {
            var selected = Items.Where(i => i.IsSelected).Select(i => i.File).ToList();
            var results = await Task.Run(() => _cleaner.Remove(selected));

            var removed = results.Where(r => r.Outcome == RemovalOutcome.Removed).ToList();
            foreach (var kind in removed.Select(r => r.File.Kind).Distinct())
                _onRemoved(kind);

            var lines = new List<string> { L.F("RemoveDataResultFmt", removed.Count) };
            foreach (var r in results.Except(removed))
                lines.Add(r.Outcome == RemovalOutcome.InUse
                    ? L.F("RemoveDataInUseFmt", r.File.Path)
                    : L.F("RemoveDataFailedFmt", r.File.Path, r.Error));

            await RefreshAsync();
            Message = string.Join(Environment.NewLine, lines);
            HasRemoved = true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed partial class AppFileItem : ObservableObject
{
    private readonly Action _selectionChanged;

    public AppFileItem(AppFile file, Action selectionChanged)
    {
        File = file;
        _selectionChanged = selectionChanged;
        // A backup may be the only way back to an earlier version of a settings file.
        _isSelected = file.Kind != AppFileKind.SettingsBackup;
    }

    public AppFile File { get; }

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => _selectionChanged();

    public string Title => L.Get($"RemoveKind{File.Kind}");
    public string Effect => L.Get($"RemoveEffect{File.Kind}");
    public string PathAndSize => $"{File.Path} ({FormatSize(File.Size)})";
    public string AccessibleName => $"{Title}: {PathAndSize}. {Effect}";

    private static string FormatSize(long bytes) =>
        bytes >= 1 << 20
            ? (bytes / 1048576.0).ToString("N1", CultureInfo.CurrentUICulture) + " MB"
            : ((bytes + 1023) / 1024).ToString("N0", CultureInfo.CurrentUICulture) + " KB";
}
