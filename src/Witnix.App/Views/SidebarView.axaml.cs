using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Where to look, the recordings by day (or the search results), the tags and the job in progress.
public sealed partial class SidebarView : UserControl
{
    // kept from when the view is shown: a box can lose focus after it was taken out of the window
    MainWindow? window;

    public SidebarView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as MainWindow ?? window;
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void OnRecordingsKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) _ = window?.DeleteSelectedAsync();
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
    void OnFind(object? sender, RoutedEventArgs e) => Vm?.Selected?.ToggleFindCommand.Execute(null);

    async void OnUndo(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is { } rec) await rec.UndoCommand.ExecuteAsync(null);
    }

    async void OnRedo(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is { } rec) await rec.RedoCommand.ExecuteAsync(null);
    }

    /// Undo and redo are there only when there is something to undo or redo; with several
    /// recordings selected, only what works on all of them (delete).
    void OnRecordMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var rec = Vm?.Selected;
        var several = this.FindDescendant<ListBox>("RecordingsList")?.SelectedItems?.Count > 1;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var header = item.Header as string;
            item.IsEnabled = header == Tr.Get("recording.delete") || (rec is not null && !several
                && (header == Tr.Get("recording.undo") ? rec.UndoCommand.CanExecute(null)
                    : header == Tr.Get("recording.redo") ? rec.RedoCommand.CanExecute(null)
                    : header == Tr.Get("recording.reprocess") ? !rec.IsOpen : true));
        }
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
