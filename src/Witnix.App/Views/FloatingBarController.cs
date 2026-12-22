using Avalonia;
using Avalonia.Controls;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Opens and closes the floating bar as the recording, the main window, the notice and the
/// settings change.
public sealed class FloatingBarController
{
    readonly FloatingBarState state = new();
    readonly MainWindow window;
    readonly MainViewModel vm;
    int notices, pictures;
    bool ended;

    public FloatingBarController(MainWindow window, MainViewModel vm)
    {
        this.window = window;
        this.vm = vm;
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty) Refresh();
        };
        window.Closed += (_, _) =>
        {
            ended = true; // the app is quitting
            Refresh();
        };
        vm.FloatingBarChanged += Refresh;
        vm.ClearScreen = ClearScreenAsync;
        Refresh();
    }

    /// The bar while it shows.
    public FloatingBarWindow? Bar { get; private set; }

    /// It was hidden for the recording in progress: the tray offers to bring it back.
    public bool CanShowAgain => vm.Ui.FloatingBar && vm.Live is { CanDiscard: true } live && state.IsHidden(live);

    /// Something CanShowAgain depends on may have changed.
    public event Action? Changed;

    public void ShowAgain()
    {
        state.Unhide();
        Refresh();
    }

    /// The bar waits for this "recording started" notice to close.
    public void Notice(Window notice)
    {
        notices++;
        notice.Closed += (_, _) =>
        {
            notices--;
            Refresh();
        };
        Refresh();
    }

    void Hide()
    {
        if (vm.Live is { } live) state.Hide(live);
        Refresh();
    }

    void Refresh()
    {
        var away = !window.IsVisible || window.WindowState == WindowState.Minimized;
        if (!ended && state.Shows(vm.Ui.FloatingBar, vm.Live, away, notices > 0))
        {
            if (Bar is null) Open();
        }
        else if (Bar is { } bar)
        {
            Bar = null;
            bar.Close();
        }
        Changed?.Invoke();
    }

    void Open()
    {
        var bar = new FloatingBarWindow(vm, window.ShowFromTray, Hide, Native.MeetingWindows.MeetingCenter(vm.MeetingName));
        // closed by the system (Alt+F4, Cmd+W) and not by us: as hidden
        bar.Closed += (_, _) =>
        {
            if (Bar != bar) return;
            Bar = null;
            Hide();
        };
        Bar = bar;
        if (pictures == 0) bar.Show(); // else when the picture is done
    }

    async Task<Action> ClearScreenAsync()
    {
        pictures++; // counted with no bar too: one may open before the picture is done
        if (Bar is { } bar)
        {
            bar.Hide();
            await Task.Delay(150); // the compositor takes a moment to take it off the screen
        }
        return () =>
        {
            if (--pictures == 0) Bar?.Show();
        };
    }
}
