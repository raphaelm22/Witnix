using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// Several recordings selected, and what is done to all of them. What the bar acts on is
/// <see cref="Marked"/>: the rows highlighted in the lists, all of them in sight.
public sealed partial class MainViewModel
{
    // the user is picking several: a single one is then a choice too, not just the open recording
    bool picking;

    /// The bar is there, and the check boxes on every row.
    [ObservableProperty] public partial bool BatchActive { get; set; }

    [ObservableProperty] public partial string BatchTitle { get; set; } = "";

    /// The first of what is selected, by name, in one line, and how many more there are; the tip
    /// has more of them, with their dates.
    [ObservableProperty] public partial string BatchNames { get; set; } = "";
    [ObservableProperty] public partial string? BatchMore { get; set; }
    [ObservableProperty] public partial string BatchTip { get; set; } = "";

    const int BarNames = 3;
    const int ListedNames = 10;

    /// One per line, with its date, as the confirmations list them.
    public static string Listed(IReadOnlyList<RecordingItem> items)
    {
        var lines = items.Take(ListedNames).Select(r => $"• {r.Title} ({r.StartedAt.ToString("g", Tr.Culture)})").ToList();
        if (items.Count > ListedNames) lines.Add(Tr.Format("batch.more", items.Count - ListedNames));
        return string.Join('\n', lines);
    }

    /// The check box of a row: it goes in or out, and the open recording stays as it is.
    public void ToggleChecked(RecordingItem item)
    {
        // the open recording is selected on its own: a first check does not take it along
        List<RecordingItem> marked = BatchActive ? [.. Marked] : [];
        if (!marked.Remove(item)) marked.Add(item);
        picking = marked.Count > 0;
        if (!picking && SelectedItem is { } open && Shown().Contains(open)) marked.Add(open);
        SetMarked([.. Recordings.Where(marked.Contains)]);
    }

    /// Back to the open recording alone.
    public void EndBatch()
    {
        picking = false;
        SetMarked(SelectedItem is { } open && Shown().Contains(open) ? [open] : []);
    }

    void ShowBatch()
    {
        BatchActive = Marked.Count > 1 || (picking && Marked.Count == 1);
        var checkedRows = BatchActive ? Marked.ToHashSet() : [];
        foreach (var r in Recordings) r.IsChecked = checkedRows.Contains(r);
        if (!BatchActive) return;
        BatchTitle = Tr.Plural("batch.selected", Marked.Count);
        BatchNames = string.Join(", ", Marked.Take(BarNames).Select(r => r.Title));
        BatchMore = Marked.Count > BarNames ? Tr.Format("batch.more", Marked.Count - BarNames) : null;
        BatchTip = Listed(Marked);
    }

    /// Adds the tag to each that lacks it, keeping the ones it has. One whose metadata cannot be
    /// read is left alone: the whole list is written.
    public async Task AddTagAsync(IReadOnlyList<RecordingItem> items, string tag)
    {
        if (RecordingMetadata.CleanTags([tag]) is not [var clean]) return;
        var (added, had, failed) = (0, 0, 0);
        foreach (var item in items)
        {
            try
            {
                // off the UI thread: a held file is waited for
                if (await Task.Run(() => new RecordingFolder(item.Directory).LoadMetadata()) is not { } meta)
                {
                    failed++;
                }
                else if (meta.Tags.Contains(clean, StringComparer.CurrentCultureIgnoreCase))
                {
                    had++;
                }
                else
                {
                    await host.SetTagsAsync(item.Directory, RecordingMetadata.CleanTags([.. meta.Tags, clean]));
                    added++;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                AppLog.Write($"tag: {e}");
                failed++;
            }
        }
        if (failed > 0) Error = Tr.Plural("error.tag_some", failed);
        if (added + had == 0) return;
        lastMove = null; // the notice is no longer about a move: it offers no way back
        Notify(added == 0 ? Tr.Format("batch.tagged.none", clean)
            : Tr.Format(added == 1 ? "batch.tagged.one" : "batch.tagged.other", added, clean));
    }
}
