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
        // before the list moves the selection itself: it passes over the headings
        RecordingsList.AddHandler(KeyDownEvent, OnListNavigation, RoutingStrategies.Tunnel);
        RecordingsList.AddHandler(ContextRequestedEvent, OnKeyboardMenu);
        RecordingsList.PropertyChanged += (_, e) =>
        {
            // back from the search results: the selection is in sight again
            if (e.Property == IsVisibleProperty && RecordingsList.IsVisible && Vm?.SelectedItem is { } item)
                Dispatcher.UIThread.Post(() => RecordingsList.ScrollIntoView(item), DispatcherPriority.Background);
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as MainWindow ?? window;
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void OnRecordingsKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && (e.Source as Control)?.DataContext is not RecordingGroup) _ = window?.DeleteSelectedAsync();
    }

    /// The arrows stop at the date headings too; on one, left collapses it and right expands it.
    void OnListNavigation(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || e.KeyModifiers != KeyModifiers.None || (e.Source as Control)?.DataContext is not ListEntry entry) return;
        var group = entry as RecordingGroup;
        if (group is not null && e.Key is Key.Left or Key.Right)
        {
            if (group.IsCollapsed == (e.Key == Key.Right)) vm.ToggleGroupCommand.Execute(group);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down)) return;
        var next = vm.Entries.ElementAtOrDefault(vm.Entries.IndexOf(entry) + (e.Key == Key.Down ? 1 : -1));
        if (next is null || (group is null && next is RecordingItem)) return; // from row to row the list does it
        e.Handled = true;
        if (next is RecordingItem item) vm.SelectedItem = item;
        RecordingsList.ScrollIntoView(next);
        RecordingsList.UpdateLayout();
        if (RecordingsList.ContainerFromItem(next) is not { } container) return;
        var target = next is RecordingGroup ? container.FindDescendantOfType<Button>() : (Control)container;
        target?.Focus(NavigationMethod.Directional);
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
        if (RecordingsList.SelectedItems?.Contains(item) != true) vm.SelectedItem = item;
        button.FindAncestorOfType<Border>()?.RaiseEvent(new ContextRequestedEventArgs());
    }

    /// A search result opens its recording at the segment.
    void OnResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: SearchResult result } || Vm is not { } vm) return;
        if (vm.Open(result) is { } segment)
            Dispatcher.UIThread.Post(() => vm.Selected?.Reveal(segment), DispatcherPriority.Background);
    }

    // the menu of a row in the list: the row under the mouse is selected by the right click, so
    // these act on the selected recording like the "..." menu of its page
    void OnRename(object? sender, RoutedEventArgs e) => window?.Rename();

    /// With several recordings selected, only what works on all of them (move, delete).
    void OnRecordMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var rec = Vm?.Selected;
        var several = RecordingsList.SelectedItems?.OfType<RecordingItem>().Count() > 1;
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
