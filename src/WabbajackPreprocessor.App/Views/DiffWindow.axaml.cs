using Avalonia.Controls;
using Avalonia.Interactivity;
using WabbajackPreprocessor.App.ViewModels;

namespace WabbajackPreprocessor.App.Views;

public partial class DiffWindow : Window
{
    public DiffWindow()
    {
        InitializeComponent();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is DiffViewModel vm)
            await vm.LoadAsync();
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
