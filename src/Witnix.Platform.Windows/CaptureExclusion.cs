using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Witnix.Core.Settings;

namespace Witnix.Platform.Windows;

/// Leaves this process' windows out of screen sharing and captures (WDA_EXCLUDEFROMCAPTURE). It
/// works on Windows handles, not on the app's window classes: popups, the tray menu and the
/// system's own dialogs are windows too. To be used from one thread, one that pumps messages.
public sealed unsafe partial class CaptureExclusion(bool? supported = null, Func<nint, uint, bool>? apply = null, Action<string>? log = null)
    : ICaptureExclusion, IDisposable
{
    const uint None = 0, ExcludeFromCapture = 0x11;
    const uint ObjectShow = 0x8002, OutOfContext = 0;

    static readonly ConcurrentDictionary<nint, CaptureExclusion> hooks = new();
    readonly Func<nint, uint, bool> apply = apply ?? ((window, affinity) => SetWindowDisplayAffinity(window, affinity));
    nint hook;
    bool on;

    /// Windows 10 2004; older ones have no way to leave a window out (at most, paint it black).
    public bool IsSupported { get; } = supported ?? OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    public bool Set(bool on)
    {
        if (!IsSupported) return !on;
        if (!on && !this.on) return true; // nothing was hidden: nothing to touch
        this.on = on;
        var done = true;
        if (on && hook == 0)
        {
            // the windows shown from now on
            hook = SetWinEventHook(ObjectShow, ObjectShow, 0, &OnShown, (uint)Environment.ProcessId, 0, OutOfContext);
            if (hook != 0) hooks[hook] = this;
            else done = Refused("the new windows cannot be watched");
        }
        else if (!on) Unhook();
        var windows = new List<nint>();
        var list = GCHandle.Alloc(windows);
        // not a FindWindowEx walk: that one ends early, in silence, if a window closes under it
        if (!EnumWindows(&Collect, GCHandle.ToIntPtr(list))) done = Refused("the windows could not be listed");
        list.Free();
        foreach (var window in windows)
            done &= Apply(window);
        return done;
    }

    /// Hides a window about to be shown, when on: sooner than the hook, so it is never captured.
    public void Cover(nint window)
    {
        if (on) Apply(window);
    }

    public void Dispose() => Unhook();

    void Unhook()
    {
        if (hook == 0) return;
        hooks.TryRemove(hook, out _);
        UnhookWinEvent(hook);
        hook = 0;
    }

    /// False only for a window on screen: the hidden helper windows of the system may refuse, and
    /// show nothing.
    bool Apply(nint window) =>
        apply(window, on ? ExcludeFromCapture : None) || !IsWindowVisible(window)
        || Refused($"Windows did not change a window's capture affinity (error {Marshal.GetLastPInvokeError()})");

    bool Refused(string what)
    {
        log?.Invoke(what);
        return false;
    }

    [UnmanagedCallersOnly]
    static int Collect(nint window, nint list)
    {
        GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId) ((List<nint>)GCHandle.FromIntPtr(list).Target!).Add(window);
        return 1; // go on
    }

    [UnmanagedCallersOnly]
    static void OnShown(nint hook, uint e, nint window, int idObject, int idChild, uint thread, uint time)
    {
        // the window itself (not a part of it), and a top-level one
        if (window == 0 || idObject != 0 || idChild != 0 || GetAncestor(window, 2 /* GA_ROOT */) != window) return;
        if (hooks.TryGetValue(hook, out var self)) self.Cover(window);
    }

    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint window, uint affinity);
    [LibraryImport("user32.dll")] private static partial nint SetWinEventHook(uint min, uint max, nint module,
        delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback, uint process, uint thread, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint list);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint window, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
}
