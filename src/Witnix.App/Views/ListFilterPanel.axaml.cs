using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Witnix.App.Views;

/// The magnifier's panel. It opens ready to be typed in.
public sealed partial class ListFilterPanel : UserControl
{
    public ListFilterPanel() => InitializeComponent();

    /// Its X or "Done": it asks to be closed, what was chosen staying.
    public event EventHandler? Done;

    void OnDone(object? sender, RoutedEventArgs e) => Done?.Invoke(this, EventArgs.Empty);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => FilterTextBox.Focus(), DispatcherPriority.Background);
    }
}
