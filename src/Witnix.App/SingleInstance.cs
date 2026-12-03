using System.Runtime.InteropServices;

namespace Witnix.App;

/// One UI per Windows session: closing the window only hides it in the tray, so starting the app
/// again (Start menu, shortcut) must bring that window back instead of opening a second one.
static partial class SingleInstance
{
    const string Name = "Local\\Witnix.App";

    static Mutex? mutex;
    static EventWaitHandle? showRequest;

    /// True for the first UI. A later one asks the first to show its window and gets false.
    public static bool Claim()
    {
        mutex = new Mutex(initiallyOwned: true, Name, out var first);
        showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
        if (first) return true;
        // only the process the user just started may bring a window to the front: lend that to the first UI
        if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(AsfwAny);
        showRequest.Set();
        return false;
    }

    /// Runs show (on a background thread) whenever another start asks for the window.
    public static void OnShowRequested(Action show)
    {
        if (showRequest is not { } request) return; // not claimed (tests)
        new Thread(() =>
        {
            while (request.WaitOne()) show();
        }) { IsBackground = true, Name = "show requests" }.Start();
    }

    const int AsfwAny = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
