using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WabbajackPreprocessor.App.ViewModels;

namespace WabbajackPreprocessor.App.Views;

public partial class RemoveDataWindow : Window
{
    public RemoveDataWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (DataContext is not RemoveDataViewModel vm)
                return;
            // Removing disables the button that had focus; move on to the next step
            // rather than leaving keyboard users nowhere.
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(RemoveDataViewModel.IsBusy) && !vm.IsBusy && vm.HasRemoved)
                    Dispatcher.UIThread.Post(() => CloseAppButton.Focus(), DispatcherPriority.Background);
            };
            CloseWindowButton.Focus(); // the safe choice starts out focused
            await vm.LoadAsync();
        };
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void OnCloseAppClicked(object? sender, RoutedEventArgs e) =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
}
