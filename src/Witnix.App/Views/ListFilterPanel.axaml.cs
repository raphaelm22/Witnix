using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Witnix.App.Views;

/// The magnifier's panel. It opens ready to be typed in.
public sealed partial class ListFilterPanel : UserControl
{
    public ListFilterPanel() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(() => FilterTextBox.Focus(), DispatcherPriority.Background);
    }
}
