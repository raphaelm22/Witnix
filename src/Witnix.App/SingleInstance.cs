using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace Witnix.App;

/// One UI per Windows session (per user on macOS): closing the window only hides it in the tray, so
/// starting the app again (Start menu, shortcut) must bring that window back instead of opening a
/// second one.
static partial class SingleInstance
{
    const string Name = "Local\\Witnix.App";

    static Mutex? mutex;
    static EventWaitHandle? showRequest;

    /// True for the first UI. A later one asks the first to show its window and gets false.
    public static bool Claim()
    {
        if (!OperatingSystem.IsWindows()) return ClaimByPipe();
        mutex = new Mutex(initiallyOwned: true, Name, out var first);
        showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
        if (first) return true;
        // only the process the user just started may bring a window to the front: lend that to the first UI
        AllowSetForegroundWindow(AsfwAny);
        showRequest.Set();
        return false;
    }

    /// Runs show (on a background thread) whenever another start asks for the window.
    public static void OnShowRequested(Action show)
    {
        if (claimedPipe) _ = ListenAsync(show);
        if (showRequest is not { } request) return; // not claimed (tests)
        new Thread(() =>
        {
            while (request.WaitOne()) show();
        }) { IsBackground = true, Name = "show requests" }.Start();
    }

    // macOS opens an app only once by itself, but not one started by its path; and named events
    // are Windows-only, so there a connection to the first UI's pipe is the request
    static readonly string PipeName = "Witnix.App." + Environment.UserName;
    static bool claimedPipe;

    static bool ClaimByPipe()
    {
        mutex = new Mutex(initiallyOwned: true, "Global\\" + PipeName, out var first);
        if (first) return claimedPipe = true;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { }
        return false;
    }

    static async Task ListenAsync(Action show)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                show();
            }
            catch (IOException e)
            {
                AppLog.Write("show requests: " + e.Message);
                await Task.Delay(1000);
            }
        }
    }

    const int AsfwAny = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
