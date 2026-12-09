using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Witnix.App.Views;

/// "Recording started" in the corner above the tray, when a meeting started a recording by
/// itself (AutoRecord): it does not take the focus from the meeting, and goes after a while
/// unless the mouse is on it.
public sealed partial class AutoRecordWindow : Window
{
    public static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(10);

    readonly DispatcherTimer close = new() { Interval = ShownFor };
    readonly Action? open, stop, pause;

    public AutoRecordWindow() : this("", null, null) { }

    public AutoRecordWindow(string message, Action? open, Action? stop, Action? pause = null)
    {
        InitializeComponent();
        Message.Text = message;
        this.open = open;
        this.stop = stop;
        this.pause = pause;
        PauseButton.IsVisible = pause is not null;
        close.Tick += (_, _) =>
        {
            if (IsPointerOver) return;
            close.Stop();
            Close();
        };
        Opened += (_, _) =>
        {
            PlaceAboveTray();
            close.Start();
        };
        Closed += (_, _) => close.Stop();
    }

    public string MessageText => Message.Text ?? "";

    /// Bottom right of the screen's work area, where the tray is on a usual taskbar.
    void PlaceAboveTray()
    {
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var size = new PixelSize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        var margin = (int)(12 * scale);
        Position = new PixelPoint(area.Right - size.Width - margin, area.Bottom - size.Height - margin);
    }

    void OnOpen(object? sender, RoutedEventArgs e)
    {
        open?.Invoke();
        Close();
    }

    void OnPause(object? sender, RoutedEventArgs e)
    {
        pause?.Invoke();
        Close();
    }

    void OnStop(object? sender, RoutedEventArgs e)
    {
        stop?.Invoke();
        Close();
    }
}
