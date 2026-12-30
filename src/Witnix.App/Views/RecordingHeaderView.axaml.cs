using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Witnix.App.Views;

/// The selected recording's folder, name, when and tags, with what can be done with it.
public sealed partial class RecordingHeaderView : UserControl
{
    // kept from when the view is shown: a box can lose focus after it was taken out of the window
    MainWindow? window;

    public RecordingHeaderView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as MainWindow ?? window;
    }

    async void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (window?.Vm?.Selected is { } r) await r.RenameCommand.ExecuteAsync(null);
    }

    async void OnContinueRecording(object? sender, RoutedEventArgs e)
    {
        if (window?.Vm is { } vm) await vm.ContinueRecordingCommand.ExecuteAsync(null);
    }

    /// The "+ tag" box: Enter adds the tag (picking a suggestion fills the box first).
    async void OnTagKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || window?.Vm?.Selected is not { } rec) return;
        if (sender is AutoCompleteBox box) rec.NewTag = box.Text ?? "";
        e.Handled = true;
        await rec.AddTagCommand.ExecuteAsync(null);
        if (sender is AutoCompleteBox b) b.Text = "";
    }

    async void OnMove(object? sender, RoutedEventArgs e)
    {
        if (window?.Vm?.Selected?.Item is { } item) await window.MoveAsync([item]);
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

    async void OnReprocessBest(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ReprocessBestAsync();
    }

    async void OnReportProblem(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.ReportProblemAsync();
    }

    void OnMoreOpening(object? sender, EventArgs e)
    {
        if (DataContext is ViewModels.RecordingViewModel { CanRedoBest: true } && sender is MenuFlyout menu
            && menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.Name == "MenuBest") is { } best)
            window?.ShowRedoBest(best);
    }

    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.DeleteOpenAsync();
    }

    async void OnDiscard(object? sender, RoutedEventArgs e)
    {
        if (window is not null) await window.DiscardAsync();
    }

    void OnPromptsOpening(object? sender, EventArgs e) => (DataContext as ViewModels.RecordingViewModel)?.Prompt?.Refresh();

    /// Closes the list and runs the prompt. Not a Command on the button: Click comes first, and
    /// closing the list takes the button out of the tree, its Command with it.
    void OnPromptChosen(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ViewModels.PromptOption option }) return;
        this.FindControl<Button>("PromptButton")?.Flyout?.Hide();
        option.RunCommand.Execute(null);
    }

    async void OnShowPromptResult(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModels.RecordingViewModel { Prompt: { } prompt } rec) return;
        prompt.DismissCommand.Execute(null);
        rec.ShowNotesTabCommand.Execute(null);
        if (window is not null) await window.ShowLastAddedNotesAsync();
    }
}
