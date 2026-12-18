using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WabbajackPreprocessor.App.Localization;
using WabbajackPreprocessor.Core;
using WabbajackPreprocessor.Core.ChangedFiles;
using WabbajackPreprocessor.Core.Cleanup;
using WabbajackPreprocessor.Core.Mo2;
using WabbajackPreprocessor.Core.Settings;

namespace WabbajackPreprocessor.App.ViewModels;

/// <summary>
/// The Changed files tab: a manually started, cancellable scan comparing compiled mods
/// with the archives they were installed from. Report only: nothing here edits mod
/// files or the compiler settings.
/// </summary>
public partial class ChangedFilesViewModel : ObservableObject
{
    private readonly Action<string> _announce;
    private CompilerSettings? _settings;
    private Mo2Instance? _instance;
    private ChangedFilesReport? _report;
    private CancellationTokenSource? _cts;
    private ScanCache? _cache;
    private IntentionalChanges? _marks;

    /// <param name="announce">Sets the main status line, which screen readers announce.</param>
    public ChangedFilesViewModel(Action<string> announce) => _announce = announce;

    /// <summary>Raised when a row asks to show its differences; the view opens the window.</summary>
    public event Action<ChangedFileItem>? DiffRequested;

    public ObservableCollection<ChangedModGroup> Groups { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];

    /// <summary>Compiled mods the scan had no archive to compare with, by name.</summary>
    public ObservableCollection<string> ModsWithoutArchive { get; } = [];

    /// <summary>Mods whose BSA was unpacked into loose files. Information only: these
    /// files match the download, so they aren't counted as changes.</summary>
    public ObservableCollection<UnpackedBsaItem> UnpackedBsas { get; } = [];

    /// <summary>Mods whose BSA isn't loaded because its plugin is off.</summary>
    public ObservableCollection<UnloadedBsaItem> UnloadedBsas { get; } = [];

    public string? SourcePath => _instance?.SourcePath;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isScanning;

    public bool IsIdle => !IsScanning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private bool _hasContext;

    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _progressText = "";

    /// <summary>The largest read in progress and how far it has got, so one huge archive
    /// doesn't look like a hang.</summary>
    [ObservableProperty] private string _progressDetail = "";
    [ObservableProperty] private string _summary = L.Get("ScanNotYet");
    [ObservableProperty] private bool _hasProblems;
    [ObservableProperty] private bool _hasUnpackedBsas;
    [ObservableProperty] private string _unpackedBsasHeader = "";
    [ObservableProperty] private bool _hasUnloadedBsas;
    [ObservableProperty] private string _unloadedBsasHeader = "";
    [ObservableProperty] private bool _hasModsWithoutArchive;
    [ObservableProperty] private string _modsWithoutArchiveHeader = "";

    /// <summary>Changed files not marked intentional: the tab badge.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAccessibleName))]
    private int _unresolvedCount;

    /// <summary>A scan has completed for the current instance (shows the badge).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAccessibleName))]
    private bool _hasReport;

    public string TabAccessibleName => HasReport
        ? L.F("TabCountFmt", L.Get("TabChangedPlain"), UnresolvedCount)
        : L.Get("TabChangedPlain");

    [ObservableProperty] private bool _showIntentional;

    partial void OnShowIntentionalChanged(bool value) => RebuildGroups();

    /// <summary>Called after each Analyze. A different instance invalidates the report;
    /// the same instance keeps it, but re-judges fates against the (possibly edited)
    /// tag lists, since an Include or Ignore change alters what ships.</summary>
    public void SetContext(CompilerSettings settings, Mo2Instance instance)
    {
        var sameInstance = _instance is not null
            && IntentionalChanges.InstanceKey(_instance.SourcePath) == IntentionalChanges.InstanceKey(instance.SourcePath);
        _settings = settings;
        _instance = instance;
        HasContext = true;
        if (!sameInstance)
        {
            _report = null;
            HasReport = false;
            Problems.Clear();
            HasProblems = false;
            Summary = L.Get("ScanNotYet");
        }
        RebuildGroups();
    }

    /// <summary>Drops the in-memory copy of stored data that was just deleted, so a later
    /// save doesn't write it back.</summary>
    internal void ForgetStored(AppFileKind kind)
    {
        if (kind == AppFileKind.ScanCache)
            _cache = null;
        if (kind != AppFileKind.IntentionalMarks)
            return;
        _marks = null;
        RebuildGroups();
        if (_report is not null)
            Summary = BuildSummary(_report);
    }

    private bool CanScan() => HasContext && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (_settings is null || _instance is null)
            return;
        IsScanning = true;
        ProgressValue = 0;
        ProgressText = L.Get("ScanPreparing");
        _cts = new CancellationTokenSource();
        var settings = _settings;
        var instance = _instance;
        var token = _cts.Token;

        var progress = new Progress<ScanProgress>(p =>
        {
            ProgressValue = p.ModsTotal == 0 ? 0 : (double)p.ModsDone / p.ModsTotal;
            ProgressText = L.F("ScanProgressFmt", p.ModsDone, p.ModsTotal);
            ProgressDetail = DescribeActivity(p.Active);
        });

        try
        {
            var report = await Task.Run(() =>
            {
                _cache ??= ScanCache.Load();
                _marks ??= IntentionalChanges.Load();
                try
                {
                    return ChangedFilesScanner.Scan(settings, instance, _cache, progress, token);
                }
                finally
                {
                    // Even a cancelled scan's fingerprints make the next one faster.
                    TrySaveCache();
                }
            }, token);

            _report = report;
            HasReport = true;
            Problems.Clear();
            foreach (var problem in report.Problems)
                Problems.Add(L.F("ProblemArchiveUnreadableFmt", problem.Subject, problem.Detail ?? ""));
            HasProblems = Problems.Count > 0;
            RebuildGroups();
            Summary = BuildSummary(report);
            _announce(L.F("StatusScanDoneFmt", UnresolvedCount));
        }
        catch (OperationCanceledException)
        {
            _announce(L.Get("ScanCancelled"));
        }
        catch (Exception e)
        {
            _announce(L.F("ScanFailedFmt", e.Message));
        }
        finally
        {
            IsScanning = false;
            ProgressText = "";
            ProgressDetail = "";
            _cts.Dispose();
            _cts = null;
        }
    }

    private static string DescribeActivity(IReadOnlyList<ScanActivity> active)
    {
        if (active.Count == 0)
            return "";
        var a = active[0];
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        // Numbers first: a long archive name is what gets cut off.
        var percent = a.BytesTotal == 0 ? 0 : Math.Min(100, 100 * a.BytesDone / a.BytesTotal);
        var size = a.BytesTotal >= 1L << 30
            ? (a.BytesTotal / (double)(1L << 30)).ToString("N1", culture) + " GB"
            : (a.BytesTotal >> 20).ToString("N0", culture) + " MB";
        return L.F("ScanReadingFmt", percent, size, a.Name);
    }

    [RelayCommand]
    private void CancelScan() => _cts?.Cancel();

    private void TrySaveCache()
    {
        try
        {
            _cache?.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a cache that can't be saved only costs speed next time
        }
    }

    private string BuildSummary(ChangedFilesReport report)
    {
        var text = L.F("ScanSummaryFmt",
            report.ScannedAt.ToString("g", System.Globalization.CultureInfo.CurrentUICulture),
            report.ModsChecked, report.FilesChecked,
            report.Duration.ToString(@"h\:mm\:ss"), UnresolvedCount);
        if (UnloadedBsas.Count > 0)
            text += " " + L.F("ScanUnloadedFmt", UnloadedBsas.Count);
        if (UnpackedBsas.Count > 0)
            text += " " + L.F("ScanUnpackedFmt", UnpackedBsas.Count);
        if (report.ModsWithoutArchive.Count > 0)
            text += " " + L.F("ScanSkippedNoArchiveFmt", report.ModsWithoutArchive.Count);
        return text;
    }

    /// <summary>Rebuilds the grouped rows from the report: re-judging each file's fate
    /// against the current tag lists and applying intentional marks and the filter.</summary>
    private void RebuildGroups()
    {
        Groups.Clear();
        RebuildUnloadedBsas();
        RebuildUnpackedBsas();
        RebuildModsWithoutArchive();
        if (_report is null || _settings is null || _instance is null)
        {
            UnresolvedCount = 0;
            return;
        }

        var unresolved = 0;
        var items = new List<ChangedFileItem>();
        foreach (var change in _report.Changes)
        {
            if (RelPaths.IsCoveredBy(change.SourceRelativePath, _settings.Ignore))
                continue; // now ignored, so it no longer ships
            var fate = ChangedFilesScanner.Fate(change.SourceRelativePath, change.Kind, _settings);
            if (fate is null)
                continue;
            var current = change with { Fate = fate.Value };
            var intentional = _marks?.IsIntentional(_instance.SourcePath, current) == true;
            if (!intentional)
                unresolved++;
            if (intentional && !ShowIntentional)
                continue;
            items.Add(new ChangedFileItem(current, intentional, this));
        }
        UnresolvedCount = unresolved;

        foreach (var group in items.GroupBy(i => i.Change.ModName, StringComparer.OrdinalIgnoreCase))
            Groups.Add(new ChangedModGroup(group.Key, [.. group]));
    }

    private void RebuildUnloadedBsas()
    {
        UnloadedBsas.Clear();
        if (_report is not null && _settings is not null)
        {
            foreach (var bsa in _report.UnloadedBsas)
            {
                if (!RelPaths.IsCoveredBy($"mods\\{bsa.ModName}", _settings.Ignore))
                    UnloadedBsas.Add(new UnloadedBsaItem(bsa));
            }
        }
        HasUnloadedBsas = UnloadedBsas.Count > 0;
        UnloadedBsasHeader = L.F("UnloadedHeaderFmt", UnloadedBsas.Count);
    }

    private void RebuildUnpackedBsas()
    {
        UnpackedBsas.Clear();
        if (_report is not null && _settings is not null)
        {
            foreach (var bsa in _report.UnpackedBsas)
            {
                if (!RelPaths.IsCoveredBy($"mods\\{bsa.ModName}", _settings.Ignore))
                    UnpackedBsas.Add(new UnpackedBsaItem(bsa));
            }
        }
        HasUnpackedBsas = UnpackedBsas.Count > 0;
        UnpackedBsasHeader = L.F("UnpackedHeaderFmt", UnpackedBsas.Count);
    }

    private void RebuildModsWithoutArchive()
    {
        ModsWithoutArchive.Clear();
        if (_report is not null && _settings is not null)
        {
            foreach (var name in _report.ModsWithoutArchive)
            {
                if (!RelPaths.IsCoveredBy($"mods\\{name}", _settings.Ignore))
                    ModsWithoutArchive.Add(name);
            }
        }
        HasModsWithoutArchive = ModsWithoutArchive.Count > 0;
        ModsWithoutArchiveHeader = L.F("NoArchiveHeaderFmt", ModsWithoutArchive.Count);
    }

    internal void ToggleIntentional(ChangedFileItem item)
    {
        if (_instance is null || _report is null)
            return;
        _marks ??= IntentionalChanges.Load();
        if (item.IsIntentional)
            _marks.Unmark(_instance.SourcePath, item.Change);
        else
            _marks.Mark(_instance.SourcePath, item.Change);
        try
        {
            _marks.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _announce(L.F("ScanFailedFmt", e.Message));
        }
        RebuildGroups();
        if (_report is not null)
            Summary = BuildSummary(_report);
    }

    internal void RequestDiff(ChangedFileItem item) => DiffRequested?.Invoke(item);

    internal void OpenFolder(ChangedFileItem item)
    {
        if (_instance is null)
            return;
        var full = Path.Combine(_instance.SourcePath, item.Change.SourceRelativePath);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", full } });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _announce(L.F("ScanFailedFmt", e.Message));
        }
    }
}

public sealed class UnloadedBsaItem(UnloadedBsa bsa)
{
    public string ModName { get; } = bsa.ModName;

    public string Detail { get; } = L.F("UnloadedDetailFmt",
        bsa.Plugin, string.Join(", ", bsa.Profiles), string.Join(", ", bsa.BsaNames));
}

public sealed class UnpackedBsaItem(UnpackedBsa bsa)
{
    public string ModName { get; } = bsa.ModName;

    public string Detail { get; } = string.Join(" ", new[]
    {
        L.F("UnpackedFilesFmt", bsa.BsaName, bsa.FileCount),
        L.Get(bsa.BsaInMod ? "UnpackedBsaPresent" : "UnpackedBsaMissing"),
        bsa.MissingPlugin is null ? "" : L.F("UnpackedPluginMissingFmt", bsa.MissingPlugin),
    }.Where(s => s.Length > 0));
}

public sealed class ChangedModGroup(string modName, IReadOnlyList<ChangedFileItem> items)
{
    public IReadOnlyList<ChangedFileItem> Items { get; } = items;
    public string Header { get; } = L.F("TabCountFmt", modName, items.Count);
}

public sealed class ChangedFileItem
{
    private readonly ChangedFilesViewModel _owner;

    public ChangedFileItem(ChangedFile change, bool isIntentional, ChangedFilesViewModel owner)
    {
        Change = change;
        IsIntentional = isIntentional;
        _owner = owner;
        ToggleIntentionalCommand = new RelayCommand(() => _owner.ToggleIntentional(this));
        ShowDiffCommand = new RelayCommand(() => _owner.RequestDiff(this));
        OpenFolderCommand = new RelayCommand(() => _owner.OpenFolder(this));
    }

    public ChangedFile Change { get; }
    public bool IsIntentional { get; }

    public string Path => Change.RelativePath;

    public string KindText => Change.Kind == FileChangeKind.Modified ? L.Get("KindModified") : L.Get("KindAdded");

    public string FateText => Change.Fate switch
    {
        ShippingFate.ShipsAsPatch => L.Get("FateShipsAsPatch"),
        ShippingFate.ShipsAsIs => L.Get("FateShipsAsIs"),
        _ => L.Get("FateNeedsMatchOrTag"),
    };

    public string IntentionalButtonText => IsIntentional ? L.Get("UnmarkIntentionalButton") : L.Get("MarkIntentionalButton");

    public string IntentionalAccessibleName => IsIntentional
        ? L.F("UnmarkIntentionalAccessibleFmt", Path)
        : L.F("MarkIntentionalAccessibleFmt", Path);

    public string ShowDiffAccessibleName => L.F("ShowDiffAccessibleFmt", Path);
    public string OpenFolderAccessibleName => L.F("OpenFolderAccessibleFmt", Path);

    public RelayCommand ToggleIntentionalCommand { get; }
    public RelayCommand ShowDiffCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
}
