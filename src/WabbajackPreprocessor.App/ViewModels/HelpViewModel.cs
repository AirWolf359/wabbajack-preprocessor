using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using WabbajackPreprocessor.App.Localization;

namespace WabbajackPreprocessor.App.ViewModels;

/// <summary>A heading and its paragraphs. The heading is empty for an introduction.</summary>
public sealed record HelpSection(string Heading, IReadOnlyList<string> Paragraphs)
{
    public bool HasHeading => Heading.Length > 0;
}

public sealed record HelpTopic(string Title, IReadOnlyList<HelpSection> Sections);

/// <summary>The How to use window: one topic to get started, then one per tab.</summary>
public partial class HelpViewModel : ObservableObject
{
    /// <summary>Topics follow the main window's tabs, after the getting started topic.</summary>
    public static int TopicForTab(int tabIndex) => tabIndex + 1;

    public IReadOnlyList<HelpTopic> Topics { get; } =
    [
        Topic("HelpStartTitle", ("", "HelpStartIntro"), ("HelpStepsHeading", "HelpStartSteps"),
            ("HelpUndoHeading", "HelpStartUndo")),
        TabTopic("TabStalePlain", "Stale"),
        TabTopic("TabRedundantPlain", "Redundant"),
        TabTopic("TabDisabledPlain", "Disabled"),
        TabTopic("TabNoDownloadPlain", "NoDownload"),
        TabTopic("TabChangedPlain", "Changed"),
        TabTopic("TabWarningsPlain", "Warnings"),
        Topic("HelpRemoveTitle", ("", "HelpRemoveBody")),
    ];

    [ObservableProperty] private HelpTopic _selectedTopic;

    public HelpViewModel() => _selectedTopic = Topics[0];

    public void Select(int topicIndex)
    {
        if (topicIndex >= 0 && topicIndex < Topics.Count)
            SelectedTopic = Topics[topicIndex];
    }

    private static HelpTopic TabTopic(string titleKey, string name) =>
        Topic(titleKey, ("HelpWhatHeading", $"Help{name}What"), ("HelpDoHeading", $"Help{name}Do"));

    private static HelpTopic Topic(string titleKey, params (string Heading, string Body)[] sections) =>
        new(L.Get(titleKey), sections
            .Select(s => new HelpSection(s.Heading.Length == 0 ? "" : L.Get(s.Heading), Paragraphs(s.Body)))
            .ToList());

    private static List<string> Paragraphs(string key) =>
        Expand(L.Get(key)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Replaces <c>[AnalyzeButton]</c> with that control's label in the current
    /// language, so the help always names controls exactly as the app shows them.</summary>
    private static string Expand(string text) =>
        LabelToken().Replace(text, m => PlainLabel(L.Get(m.Groups[1].Value)));

    /// <summary>A menu label without its access key (<c>_Tools</c>, <c>工具(_T)</c>) or "…".</summary>
    private static string PlainLabel(string label) =>
        AccessKeySuffix().Replace(label, "").Replace("_", "").TrimEnd('…');

    [GeneratedRegex(@"\[(\w+)\]")]
    private static partial Regex LabelToken();

    [GeneratedRegex(@"\(_\w\)")]
    private static partial Regex AccessKeySuffix();
}
