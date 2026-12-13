using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

/// Recordings dragged from the panes to a folder of the tree, or to "No folder". The timeline
/// has no such place, so nothing is dragged from it.
public sealed partial class SidebarView
{
    // only within this app: nothing outside it can take or give these
    static readonly DataFormat<RecordingItem[]> DraggedRecordings = DataFormat.CreateInProcessFormat<RecordingItem[]>("witnix-recordings");

    /// How long the pointer rests on a closed folder before it opens.
    internal TimeSpan HoverTime = TimeSpan.FromMilliseconds(700);

    /// Runs the drag until it is dropped or given up (Escape). Tests have no system to run it.
    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> RunDrag = DragDrop.DoDragDropAsync;

    // as far as the pointer goes before a press is taken for a drag
    const double DragStart = 5;
    const double ScrollEdge = 36;

    PointerPressedEventArgs? press;
    Point pressedAt;
    RecordingItem? pressed;
    // the press was on a selected row: the others are let go only if it was no drag
    bool narrowing;
    bool dragging;

    // made with the first drag, shown in the window's overlay while the drag is over it
    Border? label;
    TextBlock? labelWhat, labelWhere;
    FolderRow? litFolder;
    DispatcherTimer? hover, scroll;
    FolderRow? hovered;
    ScrollViewer? scrolling;
    double scrollStep;
    // a leave also comes between two rows: it counts only when no "over" follows
    int overs;
    TopLevel? dropArea;

    void WatchDrag()
    {
        foreach (var list in (ListBox[])[TreeList, LooseList])
        {
            list.AddHandler(PointerPressedEvent, OnDragPress, RoutingStrategies.Tunnel);
            list.AddHandler(PointerMovedEvent, OnDragMove, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(PointerReleasedEvent, OnDragRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    void OnDragPress(object? sender, PointerPressedEventArgs e)
    {
        (press, pressed, narrowing) = (null, null, false);
        var list = (ListBox)sender!;
        // by the visual tree: a press in the row's menu, a popup, is not a press on the row
        if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: RecordingItem item } row
            || e.Pointer.Type == PointerType.Touch // a finger that moves is scrolling
            || e.KeyModifiers != KeyModifiers.None
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Vm is not { } vm)
            return;
        (press, pressed, pressedAt) = (e, item, e.GetPosition(this));
        if (!vm.Marked.Contains(item)) return; // the list selects it, as always
        // the list would let go of the others before a drag could take them
        narrowing = true;
        e.Handled = true;
        row.Focus(NavigationMethod.Pointer);
        list.Selection.AnchorIndex = list.IndexFromContainer(row);
    }

    void OnDragRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (narrowing && pressed is { } item) Vm?.Select([item]);
        (press, pressed, narrowing) = (null, null, false);
    }

    async void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (press is not { } trigger || pressed is not { } item || dragging || Vm is not { } vm) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            (press, pressed, narrowing) = (null, null, false);
            return;
        }
        var moved = e.GetPosition(this) - pressedAt;
        if (Math.Abs(moved.X) < DragStart && Math.Abs(moved.Y) < DragStart) return;
        (press, pressed, narrowing) = (null, null, false);
        if (!vm.Marked.Contains(item)) vm.Select([item]);
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DraggedRecordings, vm.Marked.ToArray()));
        dragging = true;
        try
        {
            await RunDrag(trigger, data, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            AppLog.Write($"drag: {ex}");
        }
        finally
        {
            dragging = false;
            EndDrag();
        }
    }

    // the whole window takes the drag, so that what is said follows the pointer everywhere
    void TakeDrops(TopLevel? top)
    {
        if (dropArea is not null)
        {
            DragDrop.SetAllowDrop(dropArea, false);
            DragDrop.RemoveDragOverHandler(dropArea, OnDragOver);
            DragDrop.RemoveDragLeaveHandler(dropArea, OnDragLeave);
            DragDrop.RemoveDropHandler(dropArea, OnDrop);
            EndDrag();
        }
        dropArea = top;
        if (top is null) return;
        DragDrop.SetAllowDrop(top, true);
        DragDrop.AddDragOverHandler(top, OnDragOver);
        DragDrop.AddDragLeaveHandler(top, OnDragLeave);
        DragDrop.AddDropHandler(top, OnDrop);
    }

    /// The folder under the pointer (null: "No folder"), if it is over a place for recordings.
    /// The rows being dragged are no such place: a hand that shakes while clicking one of them
    /// would otherwise send the others to its folder.
    bool Place(object? source, RecordingItem[] dragged, out FolderPath? folder, out FolderRow? row)
    {
        (folder, row) = (null, null);
        if (source is not Visual visual || !Panes.IsEffectivelyVisible) return false;
        var path = visual.GetSelfAndVisualAncestors().ToList();
        var under = path.OfType<ListBoxItem>().FirstOrDefault()?.DataContext;
        if (under is RecordingItem held && dragged.Contains(held)) return false;
        if (path.Contains(LoosePane)) return true;
        if (!path.Contains(TreeList) || under is not ListEntry entry || Vm is not { } vm)
            return false;
        // a row inside a folder stands for it
        folder = entry switch
        {
            FolderRow f => f.Path,
            RecordingItem r => r.Folder,
            NoteRow n => vm.TreeRows.Take(vm.TreeRows.IndexOf(n)).OfType<FolderRow>().LastOrDefault()?.Path,
            _ => null,
        };
        if (folder is not { } found) return false;
        row = vm.TreeRows.OfType<FolderRow>().FirstOrDefault(f => Equals(f.Path, found));
        return true;
    }

    void OnDragOver(object? sender, DragEventArgs e)
    {
        overs++;
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (e.DataTransfer.TryGetValue(DraggedRecordings) is not { } items) return;
        var found = Place(e.Source, items, out var folder, out var row);
        var moving = found ? MainViewModel.Movable(items, folder) : [];
        var valid = moving.Count > 0;
        if (valid) e.DragEffects = DragDropEffects.Move;
        Light(valid ? row : null, valid && folder is null);
        // a folder opens even when it already has them: its subfolders are inside
        Hover(e.Source is Visual v && v.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FolderRow under ? under : null);
        AutoScroll(e);
        // where it can be dropped, only what will move is counted
        Say(e, MainViewModel.DragWhat(valid ? moving : items), found ? MainViewModel.DragWhere(items, folder) : Tr.Get("drag.nowhere"), valid);
    }

    void OnDragLeave(object? sender, DragEventArgs e)
    {
        var seen = overs;
        Dispatcher.UIThread.Post(() =>
        {
            if (seen == overs) EndDrag();
        }, DispatcherPriority.Background);
    }

    async void OnDrop(object? sender, DragEventArgs e)
    {
        overs++;
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        EndDrag();
        if (e.DataTransfer.TryGetValue(DraggedRecordings) is not { } items || !Place(e.Source, items, out var folder, out _) || Vm is not { } vm) return;
        var moving = MainViewModel.Movable(items, folder);
        if (moving.Count == 0) return;
        e.DragEffects = DragDropEffects.Move;
        await vm.MoveAsync(moving, folder);
    }

    void Light(FolderRow? row, bool loose)
    {
        if (litFolder != row)
        {
            if (litFolder is not null) litFolder.IsDropTarget = false;
            litFolder = row;
            if (row is not null) row.IsDropTarget = true;
        }
        LoosePane.Classes.Set("droptarget", loose);
    }

    void Hover(FolderRow? row)
    {
        if (hovered == row) return;
        hovered = row;
        hover?.Stop();
        if (row is not { IsCollapsed: true }) return;
        if (hover is null)
        {
            hover = new DispatcherTimer();
            hover.Tick += (_, _) =>
            {
                hover.Stop();
                if (hovered is { IsCollapsed: true } closed) Vm?.ToggleFolderCommand.Execute(closed);
            };
        }
        hover.Interval = HoverTime;
        hover.Start();
    }

    void AutoScroll(DragEventArgs e)
    {
        scrolling = null;
        scrollStep = 0;
        foreach (var list in (ListBox[])[TreeList, LooseList])
        {
            if (!list.IsEffectivelyVisible) continue;
            var at = e.GetPosition(list);
            if (at.X < 0 || at.X > list.Bounds.Width || at.Y < 0 || at.Y > list.Bounds.Height) continue;
            // in a short pane the two edges leave a still middle
            var edge = Math.Min(ScrollEdge, list.Bounds.Height / 3);
            if (at.Y < edge) scrollStep = -Math.Max(4, (edge - at.Y) / 2);
            else if (at.Y > list.Bounds.Height - edge) scrollStep = Math.Max(4, (at.Y - (list.Bounds.Height - edge)) / 2);
            scrolling = list.FindDescendantOfType<ScrollViewer>();
        }
        if (scrollStep == 0)
        {
            scroll?.Stop();
            return;
        }
        if (scroll is null)
        {
            scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            scroll.Tick += (_, _) =>
            {
                if (scrolling is not { } viewer) return;
                var max = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
                viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + scrollStep, 0, max));
            };
        }
        scroll.Start();
    }

    /// Beside the pointer: what is being dragged and where it would go.
    void Say(DragEventArgs e, string what, string where, bool valid)
    {
        if (OverlayLayer.GetOverlayLayer(this) is not { } overlay) return;
        if (label is null)
        {
            labelWhat = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
            labelWhere = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            label = new Border { Name = "DragLabel", IsHitTestVisible = false, Child = new StackPanel { Spacing = 2, Children = { labelWhat, labelWhere } } };
            label.Classes.Add("draglabel");
        }
        labelWhat!.Text = what;
        labelWhere!.Text = where;
        label.Classes.Set("valid", valid);
        if (!overlay.Children.Contains(label)) overlay.Children.Add(label);

        label.Measure(Size.Infinity);
        // the window's size: the layer has none before it is first laid out with the label in it
        var (at, size, room) = (e.GetPosition(overlay), label.DesiredSize, dropArea!.ClientSize);
        // below and right of the pointer, or above it at the window's bottom
        Canvas.SetLeft(label, Math.Max(0, Math.Min(at.X + 16, room.Width - size.Width)));
        Canvas.SetTop(label, at.Y + 20 + size.Height <= room.Height ? at.Y + 20 : Math.Max(0, at.Y - size.Height - 8));
    }

    void EndDrag()
    {
        Light(null, false);
        Hover(null);
        scroll?.Stop();
        if (label?.Parent is Panel shown) shown.Children.Remove(label);
    }
}
