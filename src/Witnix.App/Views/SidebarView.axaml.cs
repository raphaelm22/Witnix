using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

/// Where to look, the recordings by day (or the search results) and the tags.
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
            list.AddHandler(ContextRequestedEvent, OnRowMenuRequested, RoutingStrategies.Tunnel);
            list.AddHandler(ContextRequestedEvent, OnKeyboardMenu);
        }
        WatchPanes();
        WatchDrag();
        WatchTags();
        // a narrow sidebar: the views' names are worth more than their icons
        ViewTabs.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) ViewTabs.Classes.Set("narrow", ViewTabs.Bounds.Width < NarrowTabs);
        };
        // back from the search results (or to this view): the selection is in sight again
        RecordingsList.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !RecordingsList.IsVisible) return;
            Settle(RecordingsList);
            ComeIn();
            ScrollToSelected();
        };
        Panes.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !Panes.IsVisible) return;
            ComeIn();
            ScrollToSelected();
        };
    }

    /// Shown again, a list guesses where its first row goes, some pixels off, and puts it right at
    /// the next layout, which was the first pointer over a row: a jump. Here before it is drawn.
    static void Settle(ListBox list)
    {
        EventHandler? laidOut = null;
        list.LayoutUpdated += laidOut = (_, _) =>
        {
            if (!list.GetRealizedContainers().Any()) return;
            list.LayoutUpdated -= laidOut;
            list.ItemsPanelRoot?.InvalidateMeasure();
        };
    }

    /// The rows in sight, from the top: as the app has read them, and as one view takes the other's place.
    internal void ComeIn()
    {
        foreach (var list in new[] { RecordingsList, TreeList, LooseList })
            if (list.IsVisible) Theming.Motion.Cascade(list);
    }

    const double NarrowTabs = 230;

    // the panel was opened from the keyboard: the magnifier shows it has the focus back
    bool filterByKeyboard;

    /// Ctrl+Shift+F.
    internal void OpenFilter()
    {
        filterByKeyboard = true;
        FilterButton.Flyout?.ShowAt(FilterButton);
    }

    /// The focus that went away with the panel goes back to the magnifier; one the user put
    /// elsewhere (a click, the search box) stays.
    void OnFilterClosed(object? sender, EventArgs e)
    {
        var method = filterByKeyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        filterByKeyboard = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (window?.FocusManager?.GetFocusedElement() is Visual focused && focused.IsAttachedToVisualTree()
                && TopLevel.GetTopLevel(focused) == window) return;
            FilterButton.Focus(method);
        }, DispatcherPriority.Background);
    }

    void OnFilterOpening(object? sender, EventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.ClearSearchCommand.Execute(null); // the list is what is filtered
        vm.PersonQuery = "";
        // no taller than the window has room for, under the magnifier
        if (sender is Flyout { Content: ListFilterPanel panel } && window is not null && FilterButton.TranslatePoint(default, window) is { } at)
            panel.MaxHeight = window.ClientSize.Height - at.Y - 10;
    }

    void OnFilterDone(object? sender, EventArgs e) => FilterButton.Flyout?.Hide();

    void ScrollToSelected() => Dispatcher.UIThread.Post(() =>
    {
        if (Vm?.SelectedItem is not { } item) return;
        foreach (var list in (ListBox[])[RecordingsList, TreeList, LooseList])
            if (list.IsEffectivelyVisible && list.ItemsSource is IList<ListEntry> rows && rows.Contains(item)) list.ScrollIntoView(item);
    }, DispatcherPriority.Background);

    void ScrollToFolder(FolderRow row) => Dispatcher.UIThread.Post(() => TreeList.ScrollIntoView(row), DispatcherPriority.Background);

    // posted: after a menu gives the focus back to the row, and once the box is in sight
    void EditFolder(FolderRow row) => Dispatcher.UIThread.Post(() =>
    {
        TreeList.ScrollIntoView(row);
        TreeList.UpdateLayout();
        if (TreeList.ContainerFromItem(row)?.FindDescendantOfType<TextBox>() is not { } box) return;
        box.Focus();
        box.SelectAll();
    }, DispatcherPriority.Background);

    void FocusFolder(FolderRow row) => Dispatcher.UIThread.Post(() =>
    {
        TreeList.ScrollIntoView(row);
        TreeList.UpdateLayout();
        TreeList.ContainerFromItem(row)?.FindDescendantOfType<Button>()?.Focus(NavigationMethod.Directional);
    }, DispatcherPriority.Background);

    void OnRenameKey(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: FolderRow row } || Vm is not { } vm) return;
        if (e.Key == Key.Enter) _ = vm.CommitRenameAsync(row);
        else if (e.Key == Key.Escape)
        {
            vm.CancelRename();
            FocusFolder(row);
        }
        else if (e.Key != Key.F2) return; // F2 would go to rename the open recording
        e.Handled = true;
    }

    /// Leaving the box gives the rename up, never does it; its own menu is not leaving it.
    void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!box.IsFocused && box.ContextFlyout?.IsOpen != true && box.DataContext is FolderRow { IsEditing: true }) Vm?.CancelRename();
        }, DispatcherPriority.Background);
    }

    static FolderRow? RowOf(object? sender) => (sender as Control)?.DataContext as FolderRow;

    async void OnNewSubfolder(object? sender, RoutedEventArgs e)
    {
        if (window is not null && Vm is { } vm && RowOf(sender) is { } row)
            await new NewFolderWindow(new NewFolderViewModel(vm.CreateFolderAsync, row.Path)).ShowDialog(window);
    }

    void OnRenameFolder(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) Vm?.BeginRename(row);
    }

    async void OnMoveFolder(object? sender, RoutedEventArgs e)
    {
        if (window is null || Vm is not { } vm || RowOf(sender) is not { } row) return;
        var folder = row.Path; // the row may be another by the time the questions are answered
        var picker = new MoveWindow(new MoveViewModel(folder, vm.MoveTargets(folder), vm.FolderContents(folder)));
        if (await picker.ShowDialog<FolderOption?>(window) is { } chosen) await AskAndMoveFolderAsync(folder, chosen.Destination);
    }

    /// The menu's and the drag's: nothing moves without a yes to both whole paths.
    async Task AskAndMoveFolderAsync(FolderPath folder, FolderPath? into)
    {
        if (window is null || Vm is not { } vm) return;
        var (question, merge) = vm.MoveFolderQuestion(folder, into);
        var confirm = new ConfirmWindow(Tr.Get("folder.move.confirm.title"), question, Tr.Get("folder.move.confirm.yes"));
        if (await confirm.ShowDialog<bool>(window)) await vm.MoveFolderAsync(folder, into, merge);
    }

    void OnDeleteFolder(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _ = DeleteFolderAsync(row.Path);
    }

    async Task DeleteFolderAsync(FolderPath folder)
    {
        if (window is null || Vm is not { } vm) return;
        var confirm = new ConfirmWindow(Tr.Get("folder.delete.title"), vm.DeleteFolderQuestion(folder), Tr.Get("folder.menu.delete"));
        if (await confirm.ShowDialog<bool>(window)) await vm.DeleteFolderAsync(folder);
    }

    async void OnNewFolder(object? sender, RoutedEventArgs e)
    {
        if (window is not null && Vm is { } vm) await new NewFolderWindow(new NewFolderViewModel(vm.CreateFolderAsync)).ShowDialog(window);
    }

    // an open pane never gets smaller than its heading and a row
    const double MinPane = 86;
    const double SplitStep = 0.05;

    // Ctrl is held: what is selected in the other pane stays
    bool extending;
    // Ctrl or Shift: several are being selected
    bool several;
    bool reflecting;
    MainViewModel? watched;

    void WatchPanes()
    {
        foreach (var list in Lists)
        {
            list.AddHandler(PointerPressedEvent, (_, e) => Held(e.KeyModifiers), RoutingStrategies.Tunnel);
            list.AddHandler(KeyDownEvent, (_, e) => Held(e.KeyModifiers), RoutingStrategies.Tunnel);
            list.AddHandler(PointerPressedEvent, OnPaneClicked, RoutingStrategies.Bubble, handledEventsToo: true);
            list.SelectionChanged += OnPaneSelection;
        }

        Wire(PaneSplit, () => Panes.RowDefinitions[0].ActualHeight, () => Split(Share()), () => Split(Witnix.Core.Settings.UiSettings.DefaultFoldersSplit), StepPanes);
    }

    /// What both dividers do: a drag is kept, a double click or Enter puts back the default, and
    /// the up (-1) and down (1) arrows move it.
    static void Wire(GridSplitter split, Func<double> size, Action dragged, Action reset, Action<int> step)
    {
        // the release of a double click ends a "drag" too: it must not be taken for one
        var halved = false;
        var from = 0.0; // the event's vector is not zero in a click that moved nothing
        split.DragStarted += (_, _) => (halved, from) = (false, size());
        split.DragCompleted += (_, _) =>
        {
            // nor a plain click: what a small window shows is not what was chosen
            if (!halved && Math.Abs(size() - from) >= 1) dragged();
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
        Wire(TagsSplit, () => Layout.RowDefinitions[4].Height.Value, () => SizeTags(ShownTags), () => SizeTags(Witnix.Core.Settings.UiSettings.DefaultTagsHeight),
            step =>
            {
                // up with no room left changes nothing: a bigger height chosen before stays
                if (step > 0 || ShownTags < TagsRoom() - 0.5) SizeTags(ShownTags - step * TagRow);
            });
        // the window, the batch bar or the headings above took or gave room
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
            watched.FolderEditRequested -= EditFolder;
            watched.FolderFocusRequested -= FocusFolder;
        }
        watched = Vm;
        if (watched is null) return;
        watched.PropertyChanged += OnVmChanged;
        watched.RevealRequested += ScrollToSelected;
        watched.FolderRevealRequested += ScrollToFolder;
        watched.FolderEditRequested += EditFolder;
        watched.FolderFocusRequested += FocusFolder;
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
            case nameof(MainViewModel.ShowingResults) when Vm is { ShowingResults: true }:
                FilterButton.Flyout?.Hide();
                break;
            case nameof(MainViewModel.SidebarCollapsed):
                if (Vm is { SidebarCollapsed: true }) FilterButton.Flyout?.Hide();
                else ScrollToSelected();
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

    ListBox[] Lists => [RecordingsList, TreeList, LooseList];

    void Held(KeyModifiers modifiers)
    {
        extending = modifiers.HasFlag(Shortcuts.Command);
        several = extending || modifiers.HasFlag(KeyModifiers.Shift);
    }

    void OnPaneSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (reflecting || Vm is not { Rebuilding: false } vm || sender is not ListBox list || !ReferenceEquals(e.Source, list)
            || vm.FoldersView == (list == RecordingsList)) return;
        var other = list == TreeList ? vm.LooseRows : list == LooseList ? vm.TreeRows : null;
        vm.Select([.. list.SelectedItems!.OfType<RecordingItem>(), .. extending && other is not null ? vm.Marked.Where(other.Contains) : []], several);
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
        foreach (var list in Lists)
        {
            list.Classes.Set("selecting", vm.BatchActive);
            if (list.ItemsSource is not IList<ListEntry> rows || list.SelectedItems is not { } selected) continue;
            var wanted = vm.Marked.Where(rows.Contains).ToList();
            // only the difference: emptying it first would scroll the list to what comes back
            foreach (var item in selected.Cast<object>().Where(i => !wanted.Contains(i)).ToList()) selected.Remove(item);
            foreach (var item in wanted.Where(i => !selected.Contains(i))) selected.Add(item);
        }
        reflecting = false;
    }

    void OnCheck(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: RecordingItem item }) Check(item);
    }

    /// The row's menu: the first one selected, and from then on every row has its box.
    void OnSelect(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: RecordingItem item }) Check(item);
    }

    void Check(RecordingItem item)
    {
        if (Vm is not { } vm) return;
        vm.ToggleChecked(item);
        // Shift+click goes on from here
        foreach (var list in Lists)
        {
            if (!list.IsEffectivelyVisible || list.ContainerFromItem(item) is not { } row) continue;
            row.Focus(NavigationMethod.Pointer);
            list.Selection.AnchorIndex = list.IndexFromContainer(row);
        }
    }

    void OnBatchCancel(object? sender, RoutedEventArgs e) => Vm?.EndBatch();

    async void OnBatchMove(object? sender, RoutedEventArgs e)
    {
        if (window is not null && Vm is { } vm && await window.MoveAsync(vm.Marked)) vm.EndBatch();
    }

    async void OnBatchTag(object? sender, RoutedEventArgs e)
    {
        if (window is null || Vm is not { Marked.Count: > 0 } vm) return;
        var items = vm.Marked;
        var dialog = new TagWindow(items, [.. vm.TagFilters.Select(t => t.Name)]);
        if (await dialog.ShowDialog<string?>(window) is not { } tag) return;
        await vm.AddTagAsync(items, tag);
        vm.EndBatch();
    }

    async void OnBatchDelete(object? sender, RoutedEventArgs e)
    {
        if (window is not null && Vm is { } vm) await window.DeleteAsync(vm.Marked);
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

    void OnRailRecording(object? sender, RoutedEventArgs e)
    {
        _ = Vm?.SetSidebarCollapsedAsync(false);
        Vm?.ShowLiveCommand.Execute(null);
    }

    void OnRailJob(object? sender, RoutedEventArgs e)
    {
        _ = Vm?.SetSidebarCollapsedAsync(false);
        Vm?.ShowRunningCommand.Execute(null);
    }

    void OnRecordingsKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || (e.Source as Control)?.DataContext is HeadingEntry) return;
        // only what is selected in sight: the open recording may be folded away
        if (Vm is { Marked.Count: 0 }) return;
        _ = window?.DeleteSelectedAsync();
    }

    /// The arrows stop at the headings and folders too; on one, left collapses it and right expands it.
    void OnListNavigation(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return; // a folder's name being typed: its keys are the box's
        if (sender is not ListBox { ItemsSource: IList<ListEntry> rows } list
            || Vm is not { } vm || e.KeyModifiers != KeyModifiers.None || (e.Source as Control)?.DataContext is not ListEntry entry) return;
        if (e.Key == Key.Space && entry is RecordingItem spaced && e.Source is ListBoxItem)
        {
            vm.ToggleChecked(spaced);
            e.Handled = true;
            return;
        }
        if (entry is FolderRow folder && e.Key is Key.F2 or Key.Delete)
        {
            if (e.Key == Key.F2) vm.BeginRename(folder);
            else _ = DeleteFolderAsync(folder.Path);
            e.Handled = true;
            return;
        }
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
        // from row to row the list does it, except while several are picked: the arrows then
        // only walk, so that what is checked stays
        if (next is null || (!vm.BatchActive && heading is null && next is RecordingItem && at == rows.IndexOf(entry) + step)) return;
        e.Handled = true;
        if (next is RecordingItem item && !vm.BatchActive)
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
        if (e.Source is not ListBoxItem item) return;
        Control? row = item.DataContext is FolderRow
            ? item.GetVisualDescendants().OfType<Button>().FirstOrDefault()
            : item.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row"));
        if (row is null) return;
        row.RaiseEvent(new ContextRequestedEventArgs());
        e.Handled = true;
    }

    void OnMore(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        // the menu's opening sorts out the selection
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

    /// The menu is about its row: one outside the selection takes its place, and a single one
    /// is opened, as most of the menu acts on the open recording.
    void OnRowMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control { DataContext: RecordingItem row } source || source is ListBoxItem || Vm is not { } vm) return;
        if (!vm.Marked.Contains(row)) vm.Select([row]);
        else if (vm.Marked.Count == 1) vm.SelectedItem = row;
    }

    /// With several recordings selected, only what works on all of them (move, delete), saying
    /// how many.
    void OnRecordMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu || Vm is not { } vm) return;
        var rec = vm.Selected;
        var count = vm.Marked.Count;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var all = item.Name is "MenuMove" or "MenuDelete";
            item.IsEnabled = all || (rec is not null && count <= 1 && (item.Name != "MenuReprocess" || !rec.IsOpen));
            if (item.Name == "MenuReprocessBest")
            {
                item.IsVisible = count <= 1 && rec?.CanRedoBest == true;
                if (item.IsVisible) window?.ShowRedoBest(item);
            }
            if (item.Name == "MenuSelect")
            {
                item.IsVisible = !vm.BatchActive; // then the rows have their boxes
                ToolTip.SetTip(item, Tr.Format("batch.check.tip", Shortcuts.CommandName));
            }
            if (item.Name == "MenuMove") item.Header = count > 1 ? Tr.Format("batch.menu.move", count) : Tr.Get("folder.move");
            if (item.Name == "MenuDelete") item.Header = count > 1 ? Tr.Format("batch.menu.delete", count) : Tr.Get("recording.delete");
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

    async void OnReprocessBest(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ReprocessBestAsync();
    }

    async void OnReprocess(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ReprocessAsync();
    }

    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.DeleteSelectedAsync();
    }
}
