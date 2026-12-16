using System.Runtime.InteropServices;

namespace Witnix.Platform.Mac;

/// Control+Option+S from any app. Both on the UI thread, where it is raised too.
public static unsafe class HotKey
{
    static Action? pressed;

    /// False when another program already has the key.
    public static bool Register(Action onPressed)
    {
        pressed = onPressed;
        return Native.HotKeyOn(&OnPressed) != 0;
    }

    public static void Unregister() => Native.HotKeyOff();

    [UnmanagedCallersOnly]
    static void OnPressed()
    {
        try { pressed?.Invoke(); } catch (Exception) { /* cannot cross into Carbon's handler */ }
    }
}
