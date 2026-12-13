using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Where to look, the recordings by day (or the search results), the tags and the job in progress.
public sealed partial class SidebarView : UserControl
{
    // kept from when the view is shown: a box can lose focus after it was taken out of the window
    MainWindow? window;

    public SidebarView()
    {
        InitializeComponent();
        // before a list moves the selection itself: it passes over the headings
        foreach (var list in (ListBox[])[RecordingsList, TreeList, LooseList])
        {
            list.AddHandler(KeyDownEvent, OnListNavigation, RoutingStrategies.Tunnel);
            list.AddHandler(ContextRequestedEvent, OnKeyboardMenu);
        }
        WatchPanes();
        WatchDrag();
        WatchTags();
        // back from the search results (or to this view): the selection is in sight again
        RecordingsList.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && RecordingsList.IsVisible) ScrollToSelected();
        };
        Panes.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && Panes.IsVisible) ScrollToSelected();
        };
    }

    void ScrollToSelected() => Dispatcher.UIThread.Post(() =>
    {
        if (Vm?.SelectedItem is not { } item) return;
        foreach (var list in (ListBox[])[RecordingsList, TreeList, LooseList])
            if (list.IsEffectivelyVisible && list.ItemsSource is IList<ListEntry> rows && rows.Contains(item)) list.ScrollIntoView(item);
    }, DispatcherPriority.Background);

    void ScrollToFolder(FolderRow row) => Dispatcher.UIThread.Post(() => TreeList.ScrollIntoView(row), DispatcherPriority.Background);

    async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (window is not null && Vm is { } vm) await new NewFolderWindow(new NewFolderViewModel(vm.CreateFolderAsync)).ShowDialog(window);
    }

    // an open pane never gets smaller than its heading and a row
    const double MinPane = 86;
    const double SplitStep = 0.05;

    // Ctrl is held: what is selected in the other pane stays
    bool extending;
    bool reflecting;
    MainViewModel? watched;

    void WatchPanes()
    {
        foreach (var list in (ListBox[])[TreeList, LooseList])
        {
            list.AddHandler(PointerPressedEvent, (_, e) => extending = e.KeyModifiers.HasFlag(KeyModifiers.Control), RoutingStrategies.Tunnel);
            list.AddHandler(KeyDownEvent, (_, e) => extending = e.KeyModifiers.HasFlag(KeyModifiers.Control), RoutingStrategies.Tunnel);
            list.AddHandler(PointerPressedEvent, OnPaneClicked, RoutingStrategies.Bubble, handledEventsToo: true);
            list.SelectionChanged += OnPaneSelection;
        }

        Wire(PaneSplit, () => Split(Share()), () => Split(Witnix.Core.Settings.UiSettings.DefaultFoldersSplit), StepPanes);
    }

    /// What both dividers do: a drag is kept, a double click or Enter puts back the default, and
    /// the up (-1) and down (1) arrows move it.
    static void Wire(GridSplitter split, Action dragged, Action reset, Action<int> step)
    {
        // the release of a double click ends a "drag" too: it must not be taken for one
        var halved = false;
        split.DragStarted += (_, _) => halved = false;
        split.DragCompleted += (_, e) =>
        {
            // nor a plain click
            if (!halved && Math.Abs(e.Vector.Y) >= 1) dragged();
        };
        split.DoubleTapped += (_, _) =>
        {
            halved = true;
            reset();
        };
        split.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) reset();
            else if (e.Key is Key.Up or Key.Down) step(e.Key == Key.Down ? 1 : -1);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    // a row of tags, and what the list keeps in the timeline
    const double TagRow = Witnix.Core.Settings.UiSettings.MinTagsHeight, MinList = 120;

    // while the divider is held the height on screen is the user's
    bool sizingTags;

    void WatchTags()
    {
        TagsSplit.DragStarted += (_, _) => sizingTags = true;
        TagsSplit.DragCompleted += (_, _) => sizingTags = false;
        Wire(TagsSplit, () => SizeTags(ShownTags), () => SizeTags(Witnix.Core.Settings.UiSettings.DefaultTagsHeight),
            step =>
            {
                // up with no room left changes nothing: a bigger height chosen before stays
                if (step > 0 || ShownTags < TagsRoom() - 0.5) SizeTags(ShownTags - step * TagRow);
            });
        // the window, the job card or the headings above took or gave room
        Layout.LayoutUpdated += (_, _) => FitTags();
    }

    /// What the tags' block takes besides the tags.
    double TagsChrome => TagsBlock.Padding.Top + TagsBlock.Padding.Bottom + TagsHeader.DesiredSize.Height;

    double ShownTags => Layout.RowDefinitions[4].Height.Value - TagsChrome;

    /// As much as the tags can take and leave the list (or the panes) in sight.
    double TagsRoom()
    {
        var rows = Layout.RowDefinitions;
        var room = Layout.Bounds.Height - rows[0].ActualHeight - rows[1].ActualHeight - rows[3].ActualHeight - rows[5].ActualHeight
            - rows[2].MinHeight - TagsChrome;
        return Math.Max(TagRow, room);
    }

    void FitTags()
    {
        if (sizingTags || Vm is not { } vm || Layout.Bounds.Height <= 0) return;
        var (list, tags) = (Layout.RowDefinitions[2], Layout.RowDefinitions[4]);
        var min = MinList;
        if (vm.FoldersView) // the panes' margin, their mins (a closed one is its heading) and the divider
            min = 8 + (vm.FoldersPaneOpen ? MinPane : 30) + (vm.LoosePaneOpen ? MinPane : 30) + 9;
        if (list.MinHeight != min) list.MinHeight = min;
        if (!vm.ShowingTagsSplit) // no tags, or folded away: only what the block takes
        {
            tags.MinHeight = 0;
            if (!tags.Height.IsAuto) tags.Height = GridLength.Auto;
            return;
        }
        var chrome = TagsChrome;
        if (tags.MinHeight != chrome + TagRow) tags.MinHeight = chrome + TagRow;
        var height = chrome + Math.Clamp(vm.TagsHeight, TagRow, TagsRoom());
        if (!tags.Height.IsAbsolute || Math.Abs(tags.Height.Value - height) > 0.5) tags.Height = new GridLength(height);
    }

    void SizeTags(double height)
    {
        if (Vm is not { } vm) return;
        var reset = height == Witnix.Core.Settings.UiSettings.DefaultTagsHeight;
        _ = vm.SaveTagsHeightAsync(reset ? height : Math.Clamp(height, TagRow, TagsRoom()));
        sizingTags = false;
        FitTags();
        Layout.InvalidateMeasure();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (watched is not null)
        {
            watched.PropertyChanged -= OnVmChanged;
            watched.RevealRequested -= ScrollToSelected;
            watched.FolderRevealRequested -= ScrollToFolder;
        }
        watched = Vm;
        if (watched is null) return;
        watched.PropertyChanged += OnVmChanged;
        watched.RevealRequested += ScrollToSelected;
        watched.FolderRevealRequested += ScrollToFolder;
        LayoutPanes();
        // once the lists have their rows: the library may be in already
        Dispatcher.UIThread.Post(Reflect);
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Marked):
                Reflect();
                break;
            case nameof(MainViewModel.TagsHeight) or nameof(MainViewModel.ShowingTagsSplit):
                FitTags();
                break;
            case nameof(MainViewModel.FoldersView) or nameof(MainViewModel.FoldersPaneOpen)
                or nameof(MainViewModel.LoosePaneOpen) or nameof(MainViewModel.FoldersSplit):
                LayoutPanes();
                break;
        }
    }

    void LayoutPanes()
    {
        if (Vm is not { } vm) return;
        var (tree, loose) = (Panes.RowDefinitions[0], Panes.RowDefinitions[2]);
        Size(tree, vm.FoldersPaneOpen, vm.FoldersSplit);
        Size(loose, vm.LoosePaneOpen, 1 - vm.FoldersSplit);
        PaneSplit.IsVisible = vm.FoldersPaneOpen && vm.LoosePaneOpen;

        static void Size(RowDefinition row, bool open, double share)
        {
            row.MinHeight = open ? MinPane : 0;
            row.Height = open ? new GridLength(share, GridUnitType.Star) : GridLength.Auto;
        }
    }

    /// The folders' part of the two panes, as on screen.
    double Share()
    {
        var (tree, loose) = (Panes.RowDefinitions[0].ActualHeight, Panes.RowDefinitions[2].ActualHeight);
        return tree + loose > 0 ? tree / (tree + loose) : Witnix.Core.Settings.UiSettings.DefaultFoldersSplit;
    }

    void Split(double share)
    {
        if (Vm is not { } vm) return;
        _ = vm.SaveFoldersSplitAsync(share);
        LayoutPanes(); // a drag changed the rows even when the share kept is the same
    }

    void StepPanes(int step)
    {
        if (Vm is not { } vm) return;
        var room = Panes.RowDefinitions[0].ActualHeight + Panes.RowDefinitions[2].ActualHeight;
        var min = room > 0 ? Math.Min(0.5, MinPane / room) : 0;
        // no further than the mins let it go, so that the way back answers at once
        Split(Math.Clamp(vm.FoldersSplit + step * SplitStep, min, 1 - min));
    }

    void OnPaneSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (reflecting || Vm is not { FoldersView: true, Rebuilding: false } vm || sender is not ListBox list || !ReferenceEquals(e.Source, list)) return;
        var other = list == TreeList ? vm.LooseRows : vm.TreeRows;
        vm.Select([.. list.SelectedItems!.OfType<RecordingItem>(), .. extending ? vm.Marked.Where(other.Contains) : []]);
    }

    /// A plain click selects only that row, also one its list had selected already (and so says
    /// nothing), with others selected in the other pane.
    void OnPaneClicked(object? sender, PointerPressedEventArgs e)
    {
        // on a selected row the drag code waits for the button to come up
        if (narrowing || e.KeyModifiers != KeyModifiers.None || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source is Control { DataContext: RecordingItem item })
            Vm?.Select([item]);
    }

    /// The lists show the selection the view model keeps.
    void Reflect()
    {
        if (Vm is not { } vm) return;
        reflecting = true;
        foreach (var list in (ListBox[])[TreeList, LooseList])
        {
            if (list.ItemsSource is not IList<ListEntry> rows || list.SelectedItems is not { } selected) continue;
            var wanted = vm.Marked.Where(rows.Contains).ToList();
            if (selected.Count == wanted.Count && wanted.All(selected.Contains)) continue;
            selected.Clear();
            foreach (var item in wanted) selected.Add(item);
        }
        reflecting = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as MainWindow ?? window;
        TakeDrops(TopLevel.GetTopLevel(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TakeDrops(null);
        base.OnDetachedFromVisualTree(e);
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void OnRecordingsKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || (e.Source as Control)?.DataContext is HeadingEntry) return;
        // in the panes only what is in sight: the open recording may be folded away
        if (Vm is { FoldersView: true, Marked.Count: 0 }) return;
        _ = window?.DeleteSelectedAsync();
    }

    /// The arrows stop at the headings and folders too; on one, left collapses it and right expands it.
    void OnListNavigation(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox { ItemsSource: IList<ListEntry> rows } list
            || Vm is not { } vm || e.KeyModifiers != KeyModifiers.None || (e.Source as Control)?.DataContext is not ListEntry entry) return;
        var heading = entry as HeadingEntry;
        if (heading is not null && e.Key is Key.Left or Key.Right)
        {
            if (heading.IsCollapsed == (e.Key == Key.Right)) Toggle(heading);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down)) return;
        var step = e.Key == Key.Down ? 1 : -1;
        var at = rows.IndexOf(entry) + step;
        while (at >= 0 && at < rows.Count && rows[at] is NoteRow) at += step;
        var next = rows.ElementAtOrDefault(at);
        // from row to row the list does it
        if (next is null || (heading is null && next is RecordingItem && at == rows.IndexOf(entry) + step)) return;
        e.Handled = true;
        if (next is RecordingItem item)
        {
            if (vm.FoldersView)
            {
                extending = false;
                vm.Select([item]);
            }
            else vm.SelectedItem = item;
        }
        list.ScrollIntoView(next);
        list.UpdateLayout();
        if (list.ContainerFromItem(next) is not { } container) return;
        var target = next is HeadingEntry ? container.FindDescendantOfType<Button>() : (Control)container;
        target?.Focus(NavigationMethod.Directional);
    }

    void Toggle(HeadingEntry heading)
    {
        if (heading is RecordingGroup group) Vm?.ToggleGroupCommand.Execute(group);
        else if (heading is FolderRow folder) Vm?.ToggleFolderCommand.Execute(folder);
    }

    void OnFolder(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: FolderRow folder }) Vm?.ToggleFolderCommand.Execute(folder);
    }

    void OnGroup(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RecordingGroup group }) Vm?.ToggleGroupCommand.Execute(group);
    }

    /// Any button of the mouse stays on the heading's row: the list would select it.
    void OnGroupPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    void OnGroupReleased(object? sender, PointerReleasedEventArgs e) => e.Handled = true;

    /// The menu key is pressed on the list's item; the menu is the row's, inside it.
    void OnKeyboardMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not ListBoxItem item || item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row")) is not { } row) return;
        row.RaiseEvent(new ContextRequestedEventArgs());
        e.Handled = true;
    }

    void OnMore(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecordingItem item } button || Vm is not { } vm) return;
        // as the right click: a row outside the selection is selected, one of several keeps them
        var selected = vm.FoldersView ? vm.Marked.Contains(item) : RecordingsList.SelectedItems?.Contains(item) == true;
        if (!selected && vm.FoldersView) vm.Select([item]);
        else if (!selected) vm.SelectedItem = item;
        button.FindAncestorOfType<Border>()?.RaiseEvent(new ContextRequestedEventArgs());
    }

    /// A search result opens its recording where it was found.
    void OnResult(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SearchResult result } && Vm is { } vm) Reveal(vm, vm.Open(result));
    }

    /// Its meeting's title does the same, at the first thing found.
    void OnGroupResult(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SearchGroup group } && Vm is { } vm) Reveal(vm, vm.Open(group));
    }

    static void Reveal(MainViewModel vm, SegmentViewModel? segment)
    {
        if (segment is not null) Dispatcher.UIThread.Post(() => vm.Selected?.Reveal(segment), DispatcherPriority.Background);
    }

    /// The arrow down from the search box.
    internal void FocusResults() =>
        this.FindDescendant<ListBox>("ResultsList")?.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus(NavigationMethod.Directional);

    // the menu of a row in the list: the row under the mouse is selected by the right click, so
    // these act on the selected recording like the "..." menu of its page
    void OnRename(object? sender, RoutedEventArgs e) => window?.Rename();

    /// With several recordings selected, only what works on all of them (move, delete).
    void OnRecordMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var rec = Vm?.Selected;
        var several = window?.SelectedRecordings().Count > 1;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var header = item.Header as string;
            item.IsEnabled = header == Tr.Get("recording.delete") || header == Tr.Get("folder.move")
                || (rec is not null && !several && (header != Tr.Get("recording.reprocess") || !rec.IsOpen));
        }
    }

    async void OnMove(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.MoveAsync(window.SelectedRecordings());
    }

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ExportAsync();
    }

    async void OnCopyPath(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.CopyPathAsync();
    }

    void OnOpenFolder(object? sender, RoutedEventArgs e) => window?.OpenFolder();

    async void OnReprocess(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ReprocessAsync();
    }

    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.DeleteSelectedAsync();
    }
}
