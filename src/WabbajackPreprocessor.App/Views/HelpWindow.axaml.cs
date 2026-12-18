using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using WabbajackPreprocessor.App.ViewModels;

namespace WabbajackPreprocessor.App.Views;

public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        TopicList.SelectionChanged += (_, _) => TextPane.Offset = default;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        FocusSelectedTopic();
    }

    public void ShowTopic(int topicIndex)
    {
        (DataContext as HelpViewModel)?.Select(topicIndex);
        if (IsVisible)
            FocusSelectedTopic();
    }

    private void FocusSelectedTopic() =>
        (TopicList.ContainerFromIndex(TopicList.SelectedIndex) ?? TopicList).Focus();

    /// <summary>ScrollViewer itself only handles Page Up and Page Down.</summary>
    private void OnTextPaneKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: TextPane.LineDown(); break;
            case Key.Up: TextPane.LineUp(); break;
            case Key.Home: TextPane.ScrollToHome(); break;
            case Key.End: TextPane.ScrollToEnd(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();
}
