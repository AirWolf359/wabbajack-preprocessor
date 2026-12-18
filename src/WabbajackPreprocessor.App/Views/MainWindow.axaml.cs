using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using WabbajackPreprocessor.App.ViewModels;

namespace WabbajackPreprocessor.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        BrowseCommand = new AsyncRelayCommand(BrowseAsync);
        ExitCommand = new RelayCommand(Close);
        OpenSettingsCommand = new AsyncRelayCommand(() =>
            new SettingsWindow { DataContext = DataContext }.ShowDialog(this));
        // Unavailable during a scan, which would write its cache back when it finishes.
        OpenRemoveDataCommand = new AsyncRelayCommand(
            () => DataContext is MainViewModel vm
                ? new RemoveDataWindow { DataContext = vm.CreateRemoveDataViewModel() }.ShowDialog(this)
                : Task.CompletedTask,
            () => DataContext is MainViewModel { ChangedFiles.IsIdle: true });
        OpenHelpCommand = new RelayCommand(OpenHelp);
        OpenAboutCommand = new AsyncRelayCommand(() =>
            new AboutWindow().ShowDialog(this));
        OpenRepoCommand = new AsyncRelayCommand(async () =>
            await Launcher.LaunchUriAsync(new Uri(AboutWindow.RepoUrl)));
        InitializeComponent();
        DataContextChanged += OnDataContextChangedHookCounts;

        // The tab strip scrolls when the tabs outgrow the window; keep the selected
        // tab in view when the selection changes or the window shrinks.
        Tabs.SelectionChanged += (_, _) => BringSelectedTabIntoView();
        Tabs.SizeChanged += (_, _) => BringSelectedTabIntoView();
    }

    private void BringSelectedTabIntoView() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => (Tabs.ContainerFromIndex(Tabs.SelectedIndex) as Control)?.BringIntoView(),
            Avalonia.Threading.DispatcherPriority.Background);

    // A header content size change does not re-measure the tab strip on its own, so a
    // badge outgrowing its reserved width would overflow under the neighboring tab.
    // Explicitly re-measure the tabs whenever the analysis counts change.
    private void OnDataContextChangedHookCounts(object? sender, EventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;
        OpenRemoveDataCommand.NotifyCanExecuteChanged();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.StaleCount)
                or nameof(MainViewModel.RedundantCount)
                or nameof(MainViewModel.DisabledCount)
                or nameof(MainViewModel.DownloadCount)
                or nameof(MainViewModel.WarningCount)
                or nameof(MainViewModel.HasAnalysis))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(RemeasureTabs,
                    Avalonia.Threading.DispatcherPriority.Background);
            }
        };
        vm.ChangedFiles.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ChangedFilesViewModel.IsIdle))
                OpenRemoveDataCommand.NotifyCanExecuteChanged();
            if (args.PropertyName is nameof(ChangedFilesViewModel.UnresolvedCount)
                or nameof(ChangedFilesViewModel.HasReport))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(RemeasureTabs,
                    Avalonia.Threading.DispatcherPriority.Background);
            }
        };
        vm.ChangedFiles.DiffRequested += item =>
        {
            if (vm.ChangedFiles.SourcePath is { } source)
                new DiffWindow { DataContext = new DiffViewModel(item.Change, source) }.Show(this);
        };
    }

    private HelpWindow? _help;

    /// <summary>Not modal, so it can stay open while working through the tabs. Opens on
    /// the current tab's topic, or on getting started before anything is analyzed.</summary>
    private void OpenHelp()
    {
        var topic = DataContext is MainViewModel { HasAnalysis: true }
            ? HelpViewModel.TopicForTab(Tabs.SelectedIndex)
            : 0;
        if (_help is not null)
        {
            _help.ShowTopic(topic);
            _help.Activate();
            return;
        }
        _help = new HelpWindow { DataContext = new HelpViewModel() };
        _help.Closed += (_, _) => _help = null;
        _help.ShowTopic(topic);
        _help.Show(this);
    }

    private void RemeasureTabs()
    {
        foreach (var tab in Tabs.Items.OfType<TabItem>())
            tab.InvalidateMeasure();
        (Tabs.Presenter?.Panel as Control)?.InvalidateMeasure();
    }

    public IAsyncRelayCommand BrowseCommand { get; }
    public IRelayCommand ExitCommand { get; }
    public IAsyncRelayCommand OpenSettingsCommand { get; }
    public IAsyncRelayCommand OpenRemoveDataCommand { get; }
    public IRelayCommand OpenHelpCommand { get; }
    public IAsyncRelayCommand OpenAboutCommand { get; }
    public IAsyncRelayCommand OpenRepoCommand { get; }

    private async void OnBrowseClicked(object? sender, RoutedEventArgs e) => await BrowseAsync();

    private async Task BrowseAsync()
    {
        if (DataContext is not MainViewModel vm)
            return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.L.Get("FilePickerTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localization.L.Get("FilePickerFilterName"))
                {
                    Patterns = ["*.compiler_settings"],
                },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path)
        {
            vm.SettingsPath = path;
            if (vm.AnalyzeCommand.CanExecute(null))
                vm.AnalyzeCommand.Execute(null);
        }
    }
}
