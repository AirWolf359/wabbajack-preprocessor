using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WabbajackPreprocessor.App.Localization;
using WabbajackPreprocessor.Core.ChangedFiles;

namespace WabbajackPreprocessor.App.ViewModels;

public enum DiffRowKind { Same, Removed, Added, Gap }

/// <summary>One displayed line. The +/− prefix and the accessible name carry the
/// meaning, so it never rests on the background color alone.</summary>
public sealed class DiffRow(DiffRowKind kind, string text, int? oldLine, int? newLine)
{
    public DiffRowKind Kind { get; } = kind;
    public string Text { get; } = text;
    public string Prefix { get; } = kind switch { DiffRowKind.Removed => "−", DiffRowKind.Added => "+", _ => " " };
    public string OldNumber { get; } = oldLine?.ToString() ?? "";
    public string NewNumber { get; } = newLine?.ToString() ?? "";
    public bool IsRemoved => Kind == DiffRowKind.Removed;
    public bool IsAdded => Kind == DiffRowKind.Added;
    public bool IsGap => Kind == DiffRowKind.Gap;

    public string AccessibleName { get; } = kind switch
    {
        DiffRowKind.Removed => L.F("DiffLineRemovedFmt", oldLine, text),
        DiffRowKind.Added => L.F("DiffLineAddedFmt", newLine, text),
        DiffRowKind.Gap => L.Get("DiffGapAccessible"),
        _ => L.F("DiffLineSameFmt", newLine, text),
    };
}

/// <summary>Loads a changed file and its original, and shows how they differ.</summary>
public partial class DiffViewModel : ObservableObject
{
    private const long MaxBytes = 4 * 1024 * 1024;

    public DiffViewModel(ChangedFile change, string sourcePath)
    {
        Change = change;
        SourcePath = sourcePath;
        Title = L.F("DiffTitleFmt", change.RelativePath);
        _subtitle = change.Kind == FileChangeKind.Modified && change.ArchivePath is not null
            ? DescribeOriginal(change.ArchivePath, change.ArchiveBsaKey is null
                ? change.ArchiveEntryKey
                : $"{change.ArchiveBsaKey}\\{change.ArchiveEntryKey}")
            : L.Get("DiffAddedNote");
    }

    public ChangedFile Change { get; }
    public string SourcePath { get; }
    public string Title { get; }

    private static string DescribeOriginal(string archivePath, string? entryKey) =>
        L.F("DiffOriginalFmt", entryKey, Path.GetFileName(archivePath));

    public ObservableCollection<DiffRow> Rows { get; } = [];

    /// <summary>Which original is shown. May change once loaded, when another version in
    /// the archive turns out to be more similar than the one matched by name.</summary>
    [ObservableProperty] private string _subtitle;

    /// <summary>Says the original was picked from several; empty when it wasn't.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVariantNote))]
    private string _variantNote = "";

    public bool HasVariantNote => VariantNote.Length > 0;

    [ObservableProperty] private bool _isLoading = true;

    /// <summary>Shown instead of rows when there is nothing to diff (binary, too large,
    /// identical text, unreadable archive).</summary>
    [ObservableProperty] private string _message = L.Get("DiffLoading");

    [ObservableProperty] private bool _hasRows;

    public async Task LoadAsync()
    {
        try
        {
            var (rows, message, original) = await Task.Run(Build);
            if (original is { HadAlternatives: true })
            {
                Subtitle = DescribeOriginal(Change.ArchivePath!, original.EntryKey);
                VariantNote = L.Get("DiffVariantNote");
            }
            foreach (var row in rows)
                Rows.Add(row);
            HasRows = Rows.Count > 0;
            Message = message ?? "";
        }
        catch (Exception e) // read-only viewer: any failure (incl. SharpCompress's own types) is just a message
        {
            Message = L.F("DiffError", e.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private (List<DiffRow> Rows, string? Message, OriginalFile? Original) Build()
    {
        var full = Path.Combine(SourcePath, Change.SourceRelativePath);
        var info = new FileInfo(full);
        if (!info.Exists || info.Length > MaxBytes)
            return ([], L.Get("DiffTooLarge"), null);
        var current = File.ReadAllBytes(full);

        OriginalFile? found = null;
        if (Change.Kind == FileChangeKind.Modified && Change.ArchivePath is not null && Change.ArchiveEntryKey is not null)
        {
            // A BSA holds each file once, so there are no variants to choose between.
            found = Change.ArchiveBsaKey is { } bsa
                ? new OriginalFile(Change.ArchiveEntryKey,
                    ArchiveContents.ReadBsaFile(Change.ArchivePath, bsa, Change.ArchiveEntryKey, MaxBytes), false)
                : OriginalFinder.Find(
                    Change.ArchivePath, Change.ArchiveEntryKey, Change.RelativePath, current, MaxBytes);
            if (found.Content is null)
                return ([], L.Get("DiffTooLarge"), found);
        }
        var original = found?.Content;

        if (!TextDiff.LooksLikeText(current) || (original is not null && !TextDiff.LooksLikeText(original)))
            return ([], L.Get("DiffBinary"), found);

        var diff = TextDiff.Compute(original is null ? "" : TextDiff.Decode(original), TextDiff.Decode(current));
        if (diff.All(l => l.Op == DiffOp.Same))
            return ([], L.Get("DiffLineEndingsOnly"), found);

        var rows = new List<DiffRow>();
        var hunks = TextDiff.Hunks(diff, context: 3);
        for (var h = 0; h < hunks.Count; h++)
        {
            if (h > 0)
                rows.Add(new DiffRow(DiffRowKind.Gap, "⋯", null, null));
            foreach (var line in hunks[h])
            {
                var kind = line.Op switch
                {
                    DiffOp.Removed => DiffRowKind.Removed,
                    DiffOp.Added => DiffRowKind.Added,
                    _ => DiffRowKind.Same,
                };
                rows.Add(new DiffRow(kind, line.Text, line.OldLine, line.NewLine));
            }
        }
        return (rows, null, found);
    }
}
