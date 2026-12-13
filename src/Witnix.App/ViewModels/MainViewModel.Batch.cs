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

    /// The first of what is selected, by name; the tip has more of them, with their dates.
    [ObservableProperty] public partial string BatchNames { get; set; } = "";
    [ObservableProperty] public partial string BatchTip { get; set; } = "";

    const int BarNames = 3;
    const int ListedNames = 10;

    /// One per line, with its date, as the confirmations list them.
    public static string Listed(IReadOnlyList<RecordingItem> items) =>
        Some(items, ListedNames, r => $"• {r.Title} ({r.StartedAt.ToString("g", Tr.Culture)})");

    static string Some(IReadOnlyList<RecordingItem> items, int most, Func<RecordingItem, string> line)
    {
        var lines = items.Take(most).Select(line).ToList();
        if (items.Count > most) lines.Add(Tr.Format("batch.more", items.Count - most));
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
        BatchNames = Some(Marked, BarNames, r => r.Title);
        BatchTip = Listed(Marked);
    }

    /// Adds the tag to each, keeping the ones it has. One whose tags cannot be read is left
    /// alone: the whole list is written.
    public async Task AddTagAsync(IReadOnlyList<RecordingItem> items, string tag)
    {
        if (RecordingMetadata.CleanTags([tag]) is not [var clean]) return;
        var (done, failed) = (0, 0);
        foreach (var item in items)
        {
            try
            {
                if (RecordingData.Read(item.Directory, item.Data, retry: true) is not { Unread: false, Metadata: { } meta })
                {
                    failed++;
                    continue;
                }
                var tags = RecordingMetadata.CleanTags([.. meta.Tags, clean]);
                if (tags.Count > meta.Tags.Count) await host.SetTagsAsync(item.Directory, tags);
                done++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                AppLog.Write($"tag: {e}");
                failed++;
            }
        }
        if (failed > 0) Error = Tr.Plural("error.tag_some", failed);
        if (done == 0) return;
        lastMove = null; // the notice is no longer about a move: it offers no way back
        Notify(Tr.Format(done == 1 ? "batch.tagged.one" : "batch.tagged.other", done, clean));
    }
}
