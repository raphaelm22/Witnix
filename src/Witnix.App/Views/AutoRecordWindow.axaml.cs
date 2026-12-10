using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// "Recording started" in the corner above the tray, when a meeting started a recording by
/// itself (AutoRecord): it does not take the focus from the meeting, and goes after a while
/// unless the mouse is on it.
public sealed partial class AutoRecordWindow : Window
{
    readonly DispatcherTimer close = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly TimeSpan shownFor;
    TimeSpan left;
    readonly Action? open, stop, pause;

    public AutoRecordWindow() : this("", null, null) { }

    readonly UiSettings ui = new();
    readonly (int X, int Y)? meetingAt;

    /// ui: where to show it (the screen and the corner); meetingAt: where the meeting is, in pixels.
    public AutoRecordWindow(string message, Action? open, Action? stop, Action? pause = null, UiSettings? ui = null, (int X, int Y)? meetingAt = null)
    {
        this.ui = ui ?? new UiSettings();
        this.meetingAt = meetingAt;
        shownFor = left = TimeSpan.FromSeconds(UiSettings.FitNoticeSeconds(this.ui.NoticeSeconds));
        InitializeComponent();
        Message.Text = message;
        this.open = open;
        this.stop = stop;
        this.pause = pause;
        PauseButton.IsVisible = pause is not null;
        // the time left runs down, held while the mouse is on the notice
        close.Tick += (_, _) =>
        {
            if (!IsPointerOver) Advance(close.Interval);
        };
        Opened += (_, _) =>
        {
            PlaceAboveTray();
            // the window is born on one screen and moved to another: with different scales (two
            // monitors) Windows resizes it on arrival, so it is placed again once it has settled
            Dispatcher.UIThread.Post(PlaceAboveTray, DispatcherPriority.Background);
            close.Start();
        };
        ScalingChanged += (_, _) => PlaceAboveTray();
        Closed += (_, _) => close.Stop();
    }

    /// Lets time pass: the bar runs down, and the notice goes when it is empty.
    public void Advance(TimeSpan elapsed)
    {
        left -= elapsed;
        TimeLeft.Value = Math.Max(0, left / shownFor);
        if (left > TimeSpan.Zero) return;
        close.Stop();
        Close();
    }

    /// What is left of the time the notice stays, from 1 down to 0.
    public double TimeLeftFraction => TimeLeft.Value;

    public string MessageText => Message.Text ?? "";

    /// A corner of a screen's work area: by default the bottom right of the meeting's screen,
    /// where the tray is on a usual taskbar.
    void PlaceAboveTray()
    {
        if (NoticePlacement.ScreenFor(Screens.All, Screens.Primary, ui.NoticeScreen, meetingAt) is not { } screen) return;
        // the size in the target screen's pixels, whatever screen the window is on right now
        var scale = screen.Scaling;
        var height = Bounds.Height > 0 ? Bounds.Height : DesiredSize.Height;
        var size = new PixelSize((int)Math.Ceiling(Width * scale), (int)Math.Ceiling(height * scale));
        Position = NoticePlacement.Corner(screen.WorkingArea, size, (int)(12 * scale), ui.NoticeCorner);
    }

    /// Only closes the notice: the recording goes on.
    void OnClose(object? sender, RoutedEventArgs e) => Close();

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
