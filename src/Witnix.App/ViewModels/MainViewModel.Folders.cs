using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.ViewModels;

/// The sidebar's "Folders" view: the tree (flattened into rows) and the recordings in no folder,
/// each in its pane. The selection across both is kept here; the two lists only reflect it.
public sealed partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingTimeline), nameof(ShowingPanes), nameof(ShowingListTitle), nameof(ShowingTitleRow))]
    public partial bool FoldersView { get; set; }

    public bool ShowingTimeline => ShowingList && !FoldersView;
    public bool ShowingPanes => ShowingList && FoldersView && !NoMatches;

    /// The folders view says its panes' names; only the filter on them needs saying.
    public bool ShowingListTitle => ShowingList && (!FoldersView || Filtering);

    /// The line above the list takes no room when it has nothing to say.
    public bool ShowingTitleRow => ShowingListTitle || ShowingResults;

    [ObservableProperty] public partial bool FoldersPaneOpen { get; set; } = true;
    [ObservableProperty] public partial bool LoosePaneOpen { get; set; } = true;
    [ObservableProperty] public partial double FoldersSplit { get; set; } = UiSettings.DefaultFoldersSplit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingTagsSplit))]
    public partial bool TagsOpen { get; set; } = true;

    /// The divider is there only while there are tags in sight to make room for.
    public bool ShowingTagsSplit => HasTags && TagsOpen;

    public string TagCount => TagFilters.Count.ToString(Tr.Culture);

    [RelayCommand]
    Task ToggleTagsAsync()
    {
        TagsOpen = !TagsOpen;
        return SaveViewAsync();
    }

    /// The tags' height as chosen; a small window shows less of it.
    [ObservableProperty] public partial double TagsHeight { get; set; } = UiSettings.DefaultTagsHeight;

    /// How many folders there are; how many recordings are in none.
    [ObservableProperty] public partial string FolderCount { get; set; } = "";
    [ObservableProperty] public partial string LooseCount { get; set; } = "";
    [ObservableProperty] public partial string FolderCountTip { get; set; } = "";
    [ObservableProperty] public partial string LooseCountTip { get; set; } = "";
    public string TagCountTip => Tr.Plural("count.tags", TagFilters.Count);
    [ObservableProperty] public partial bool NoFolders { get; set; }
    [ObservableProperty] public partial string? LooseHint { get; set; }
    [ObservableProperty] public partial string? TreeHint { get; set; }

    public ObservableCollection<ListEntry> TreeRows { get; } = [];
    public ObservableCollection<ListEntry> LooseRows { get; } = [];

    /// The recordings selected in the list, or in the two panes: only ones in sight.
    public IReadOnlyList<RecordingItem> Marked { get; private set; } = [];

    /// The rows are changing: what the lists say of their selection meanwhile is not the user's.
    internal bool Rebuilding => rebuilding;

    /// The open recording is to be scrolled to.
    public event Action? RevealRequested;

    /// A folder just made is to be scrolled to.
    public event Action<FolderRow>? FolderRevealRequested;

    // while the app is open
    readonly HashSet<FolderPath> expanded = [];
    readonly Dictionary<FolderPath, FolderRow> folderRows = [];
    readonly Dictionary<FolderPath, NoteRow> emptyRows = [];

    /// Folded to a rail (Ctrl+B).
    [ObservableProperty] public partial bool SidebarCollapsed { get; set; }

    /// Nothing out of sight stays selected, for Delete not to act on it.
    public Task SetSidebarCollapsedAsync(bool collapsed)
    {
        if (collapsed && !SidebarCollapsed)
        {
            EndBatch();
            CancelRename();
        }
        SidebarCollapsed = collapsed;
        return SaveViewAsync();
    }

    [RelayCommand]
    Task ToggleSidebarAsync() => SetSidebarCollapsedAsync(!SidebarCollapsed);

    void ReadView()
    {
        var ui = settings.Ui;
        SidebarCollapsed = ui.SidebarCollapsed;
        FoldersPaneOpen = !ui.FoldersPaneCollapsed;
        LoosePaneOpen = !ui.LoosePaneCollapsed;
        FoldersSplit = UiSettings.Fit(ui.FoldersSplit, UiSettings.DefaultFoldersSplit, 0.05, 0.95);
        TagsHeight = UiSettings.Fit(ui.TagsHeight, UiSettings.DefaultTagsHeight, UiSettings.MinTagsHeight, UiSettings.MaxTagsHeight);
        TagsOpen = !ui.TagsCollapsed;
        if (FoldersView == ui.FoldersView) return;
        FoldersView = ui.FoldersView;
        ShowRows();
    }

    Task SaveViewAsync()
    {
        var ui = settings.Ui;
        if (ui.FoldersView == FoldersView && ui.FoldersPaneCollapsed == !FoldersPaneOpen && ui.LoosePaneCollapsed == !LoosePaneOpen
            && ui.FoldersSplit == FoldersSplit && ui.TagsHeight == TagsHeight && ui.TagsCollapsed == !TagsOpen
            && ui.SidebarCollapsed == SidebarCollapsed) return Task.CompletedTask;
        ui.FoldersView = FoldersView;
        ui.FoldersPaneCollapsed = !FoldersPaneOpen;
        ui.LoosePaneCollapsed = !LoosePaneOpen;
        ui.FoldersSplit = FoldersSplit;
        ui.TagsHeight = TagsHeight;
        ui.TagsCollapsed = !TagsOpen;
        ui.SidebarCollapsed = SidebarCollapsed;
        return TrySaveSettingsAsync(settings);
    }

    /// Timeline or folders, with the open recording still selected and in sight.
    public Task SetViewAsync(bool folders)
    {
        if (FoldersView != folders)
        {
            ClearSearch();
            EndBatch();
            CancelRename();
            var keep = SelectedItem;
            rebuilding = true; // the lists let go of rows that are about to be replaced
            FoldersView = folders;
            rebuilding = false;
            ShowRows();
            SelectedItem = keep;
            Reveal();
        }
        SidebarCollapsed = false; // the view asked for is to be seen
        return SaveViewAsync();
    }

    [RelayCommand]
    Task ShowTimelineAsync() => SetViewAsync(false);

    [RelayCommand]
    Task ShowFoldersAsync() => SetViewAsync(true);

    [RelayCommand]
    Task ToggleFoldersPaneAsync()
    {
        FoldersPaneOpen = !FoldersPaneOpen;
        Mark();
        return SaveViewAsync();
    }

    [RelayCommand]
    Task ToggleLoosePaneAsync()
    {
        LoosePaneOpen = !LoosePaneOpen;
        Mark();
        return SaveViewAsync();
    }

    public Task SaveFoldersSplitAsync(double split)
    {
        FoldersSplit = Math.Round(Math.Clamp(split, 0.05, 0.95), 3);
        return SaveViewAsync();
    }

    public Task SaveTagsHeightAsync(double height)
    {
        TagsHeight = Math.Round(Math.Clamp(height, UiSettings.MinTagsHeight, UiSettings.MaxTagsHeight));
        return SaveViewAsync();
    }

    /// Makes an empty folder (or finds the one there is) and shows it, with the way to it open.
    /// Throws when the Host cannot write the list.
    public async Task CreateFolderAsync(FolderPath folder)
    {
        var made = FolderPath.Parse(await host.CreateFolderAsync(folder.Resolve(Folders()).ToString()))!;
        ClearListFilter(); // an empty folder would be hidden by it
        Expand(made);
        ShowRows();
        if (folderRows.TryGetValue(made, out var row)) FolderRevealRequested?.Invoke(row);
        await SaveViewAsync();
    }

    [RelayCommand]
    void ToggleFolder(FolderRow row)
    {
        CancelRename();
        var set = Filtering ? closedWhileFiltering : expanded;
        if (!set.Remove(row.Path)) set.Add(row.Path);
        ShowRows();
    }

    /// The user's selection in a list. Extending (Ctrl, Shift) keeps picking several; a plain
    /// gesture starts over.
    public void Select(IReadOnlyList<RecordingItem> items, bool extend = false)
    {
        picking = extend && items.Count > 0;
        SetMarked(items);
        // none left (a Ctrl+click took the last one out): the open one stays open
        if (items.Count > 0 && (SelectedItem is null || !items.Contains(SelectedItem))) SelectedItem = items[0];
    }

    /// At start: the folders above the open recording are opened; a closed pane stays closed.
    void ShowOpenFolder()
    {
        if (SelectedItem?.Folder is { } folder) ExpandAbove(folder);
        ShowRows();
        RevealRequested?.Invoke();
    }

    /// Opens the folders above the selected recording, and its pane, then asks to scroll to it.
    void Reveal()
    {
        if (SelectedItem is not { } item) return;
        picking = false;
        if (FoldersView)
        {
            Expand(item.Folder);
            ShowRows();
            _ = SaveViewAsync();
        }
        SetMarked(Visible(item) ? [item] : []);
        RevealRequested?.Invoke();
    }

    void Expand(FolderPath? folder)
    {
        if (folder is null)
        {
            LoosePaneOpen = true;
            return;
        }
        ExpandAbove(folder);
        FoldersPaneOpen = true;
    }

    void ExpandAbove(FolderPath folder)
    {
        foreach (var path in Lineage(folder))
        {
            expanded.Add(path);
            closedWhileFiltering.Remove(path);
        }
    }

    /// The folder and those above it, the top one first.
    static IEnumerable<FolderPath> Lineage(FolderPath folder) =>
        Enumerable.Range(1, folder.Segments.Count).Select(depth => FolderPath.Parse(string.Join('/', folder.Segments.Take(depth)))!);

    /// The tree as rows: each folder, then its subfolders and its recordings when expanded.
    void BuildFolderRows(out List<ListEntry> tree, out List<ListEntry> loose)
    {
        var folders = Folders();
        var inside = new Dictionary<FolderPath, List<RecordingItem>>(); // directly in it
        var counts = new Dictionary<FolderPath, int>(); // in it or below
        var without = new List<ListEntry>();
        foreach (var r in Recordings.Where(Visible))
        {
            r.SetWhen(RowWhen.Folder);
            if (r.Folder is not { } folder)
            {
                r.Depth = 0;
                without.Add(r);
                continue;
            }
            if (!inside.TryGetValue(folder, out var own)) inside[folder] = own = [];
            own.Add(r);
            foreach (var path in Lineage(folder)) counts[path] = counts.GetValueOrDefault(path) + 1;
        }

        // filtered: only the folders with something to show, open until closed
        var found = Filtering ? counts.Keys.Concat(folders.Where(filter.Finds).SelectMany(Lineage)).ToHashSet() : null;
        var children = folders.Where(p => found?.Contains(p) != false).ToLookup(f => f.Segments.Count == 1 ? "" : string.Join('/', f.Segments.SkipLast(1)), StringComparer.OrdinalIgnoreCase);
        var rows = new List<ListEntry>();
        void Add(FolderPath path, int depth)
        {
            // the row is kept from one rebuild to the next, so that it keeps the focus
            if (!folderRows.TryGetValue(path, out var row) || row.Path.ToString() != path.ToString()) folderRows[path] = row = new FolderRow(path);
            row.Depth = depth;
            row.Count = counts.GetValueOrDefault(path);
            row.CountTip = Tr.Plural(children[path.ToString()].Any() ? "count.recordings_sub" : "count.recordings", row.Count);
            row.IsCollapsed = found is null ? !expanded.Contains(path) : closedWhileFiltering.Contains(path);
            rows.Add(row);
            if (row.IsCollapsed) return;
            var any = false;
            foreach (var child in children[path.ToString()])
            {
                any = true;
                Add(child, depth + 1);
            }
            foreach (var r in inside.GetValueOrDefault(path) ?? [])
            {
                any = true;
                r.Depth = depth + 1;
                rows.Add(r);
            }
            if (any) return;
            if (!emptyRows.TryGetValue(path, out var note)) emptyRows[path] = note = new NoteRow();
            note.Depth = depth + 1;
            note.Text = Tr.Get("folder.empty");
            rows.Add(note);
        }
        foreach (var top in children[""]) Add(top, 0);

        tree = rows;
        loose = without;
        var shown = found?.Count ?? folders.Count;
        FolderCount = shown.ToString(Tr.Culture);
        LooseCount = without.Count.ToString(Tr.Culture);
        FolderCountTip = Tr.Plural("count.folders", shown);
        LooseCountTip = Tr.Plural("count.loose", without.Count);
        NoFolders = folders.Count == 0;
        TreeHint = shown == 0 && folders.Count > 0 ? Tr.Get("folder.tree.empty_filter") : null;
        LooseHint = without.Count > 0 || Recordings.Count == 0 ? null
            : Tr.Get(Filtering ? "folder.loose.empty_filter" : "folder.loose.empty");
    }

    /// Drops from the selection what is no longer in sight; the open recording, when it is, is in it.
    void Mark()
    {
        var shown = Shown();
        var kept = Marked.Where(shown.Contains).ToList();
        if (kept.Count == 0)
        {
            picking = false;
            if (SelectedItem is { } open && shown.Contains(open)) kept.Add(open);
        }
        SetMarked(kept);
    }

    HashSet<RecordingItem> Shown() => (FoldersView
        ? (FoldersPaneOpen ? TreeRows : []).Concat(LoosePaneOpen ? LooseRows : [])
        : Entries).OfType<RecordingItem>().ToHashSet();

    // said even when the same: the lists may have dropped it while their rows changed
    void SetMarked(IReadOnlyList<RecordingItem> items)
    {
        Marked = items;
        ShowBatch();
        OnPropertyChanged(nameof(Marked));
    }
}
