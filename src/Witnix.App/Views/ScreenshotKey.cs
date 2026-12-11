using System.Runtime.InteropServices;

namespace Witnix.App.Views;

/// The screenshot key, Ctrl+Alt+S, registered with Windows for a window while recording.
static partial class ScreenshotKey
{
    public const uint Message = 0x0312; // WM_HOTKEY

    const uint Alt = 0x1, Control = 0x2, NoRepeat = 0x4000;

    /// False when another program already has the key.
    public static bool Register(nint window, int id) => RegisterHotKey(window, id, Control | Alt | NoRepeat, 'S');

    public static void Unregister(nint window, int id) => UnregisterHotKey(window, id);

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint window, int id);
}
