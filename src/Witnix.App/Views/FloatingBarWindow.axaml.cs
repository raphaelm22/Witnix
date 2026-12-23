using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Witnix.App.ViewModels;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// The floating bar: the recording's time, sound and controls, on top of the meeting. Clicking it
/// leaves the focus where it was.
public sealed partial class FloatingBarWindow : Window
{
    readonly MainViewModel? vm;
    readonly (int X, int Y)? meetingAt;
    readonly Action? open, hide;
    // while dragged: where in the bar the pointer holds it
    Point? heldAt;
    PixelPoint grabbedFrom;
    bool dragged; // moved far enough not to be a click that slipped

    public FloatingBarWindow() => InitializeComponent();

    /// meetingAt: where the meeting is, in pixels; a bar never dragged starts where the notice does.
    public FloatingBarWindow(MainViewModel vm, Action open, Action hide, (int X, int Y)? meetingAt = null) : this()
    {
        DataContext = this.vm = vm;
        this.open = open;
        this.hide = hide;
        this.meetingAt = meetingAt;
#if !MACOS
        // a click neither activates the bar nor takes the focus from the meeting's app
        const uint NoActivate = 0x08000000;
        Win32Properties.AddWindowStylesCallback(this, (style, extended) => (style, extended | NoActivate));
        Win32Properties.AddWndProcHookCallback(this, OnWindowMessage);
#endif
        Grip.PointerPressed += OnGrab;
        Grip.PointerMoved += OnDrag;
        Grip.PointerReleased += (_, e) =>
        {
            e.Pointer.Capture(null);
            Drop();
        };
        Grip.PointerCaptureLost += (_, _) => Drop();
        Opened += (_, _) =>
        {
            Place();
            // moved to a screen with another scale, Windows resizes it: placed again once settled
            Dispatcher.UIThread.Post(Place, DispatcherPriority.Background);
        };
        ScalingChanged += (_, _) => Place();
        SizeChanged += (_, _) => Place(); // "Paused" makes it wider: not past the screen's edge
    }

#if !MACOS
    static nint OnWindowMessage(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        const uint MouseActivate = 0x21;
        const int Refused = 3; // MA_NOACTIVATE
        if (msg != MouseActivate) return 0;
        handled = true;
        return Refused;
    }
#endif

    /// Where it was last dragged to, if that screen is still there; else the notice's corner.
    void Place()
    {
        if (vm is null || heldAt is not null) return;
        var size = Bounds.Width > 0 ? Bounds.Size : DesiredSize;
        var ui = vm.Ui;
        var screens = Screens.All.Select(s => (s.Bounds, s.WorkingArea, s.Scaling)).ToList();
        if (ui is { FloatingBarX: { } x, FloatingBarY: { } y } && NoticePlacement.Restore(screens, new PixelPoint(x, y), size) is { } saved)
            Position = saved;
        else if (NoticePlacement.ScreenFor(Screens.All, Screens.Primary, ui.NoticeScreen, meetingAt) is { } screen)
            Position = NoticePlacement.Corner(screen.WorkingArea, PixelSize.FromSize(size, screen.Scaling), (int)(12 * screen.Scaling), ui.NoticeCorner);
    }

    // the buttons keep their clicks to themselves: only the rest of the bar gets here
    void OnGrab(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        heldAt = e.GetPosition(this);
        grabbedFrom = Position;
        dragged = false;
        e.Pointer.Capture(Grip);
    }

    void OnDrag(object? sender, PointerEventArgs e)
    {
        if (heldAt is not { } held) return;
        var at = e.GetPosition(this);
        dragged |= Math.Abs(at.X - held.X) > 4 || Math.Abs(at.Y - held.Y) > 4;
        if (dragged) Position += this.PointToScreen(at) - this.PointToScreen(held);
    }

    void Drop()
    {
        if (heldAt is null) return;
        heldAt = null;
        if (Position == grabbedFrom) return; // a click: the bar stays wherever it is placed
        _ = vm?.SaveFloatingBarPositionAsync(Position.X, Position.Y);
        Place(); // dropped over the taskbar or past an edge: back inside now
    }

    void OnOpen(object? sender, RoutedEventArgs e) => open?.Invoke();

    void OnHide(object? sender, RoutedEventArgs e) => hide?.Invoke();
}
