#if !MACOS
using System.Runtime.InteropServices;
using Witnix.Platform.Windows;

namespace Witnix.App.Tests;

/// Against real Windows windows, never shown on screen except where a show is what is tested.
public sealed partial class CaptureExclusionTests : IDisposable
{
    const uint Excluded = 0x11;
    readonly List<nint> windows = [];

    public void Dispose()
    {
        foreach (var w in windows) DestroyWindow(w);
    }

    [Fact]
    public void Turning_it_on_and_off_reaches_the_windows_there_already()
    {
        var window = NewWindow();
        using var exclusion = new CaptureExclusion();
        Assert.True(exclusion.IsSupported);

        Assert.True(exclusion.Set(true));
        Assert.Equal(Excluded, Affinity(window));
        Assert.True(exclusion.Set(true)); // again, the same
        Assert.True(exclusion.Set(false));
        Assert.Equal(0u, Affinity(window));
    }

    [Fact]
    public void A_window_shown_later_is_born_hidden_until_it_is_turned_off()
    {
        using var exclusion = new CaptureExclusion();
        exclusion.Set(true);

        var later = NewWindow();
        Show(later);
        Assert.Equal(Excluded, Affinity(later));

        exclusion.Set(false);
        var after = NewWindow();
        Show(after);
        Assert.Equal(0u, Affinity(after));
    }

    [Fact]
    public void Unsupported_Windows_is_left_alone()
    {
        var window = NewWindow();
        using var exclusion = new CaptureExclusion(supported: false);
        Assert.False(exclusion.IsSupported);
        Assert.False(exclusion.Set(true));
        Assert.Equal(0u, Affinity(window));
        Assert.True(exclusion.Set(false)); // nothing hidden, as asked
    }

    [Fact]
    public void A_call_Windows_refuses_is_reported()
    {
        var window = NewWindow();
        using var exclusion = new CaptureExclusion(apply: (_, _) => false);
        Assert.True(exclusion.Set(true)); // off screen, a refusal shows nothing
        Show(window);
        Assert.False(exclusion.Set(true));
    }

    nint NewWindow()
    {
        const uint Popup = 0x80000000, ToolWindow = 0x80, NoActivate = 0x08000000;
        var window = CreateWindowEx(ToolWindow | NoActivate, "STATIC", "witnix test", Popup, -32000, -32000, 10, 10, 0, 0, 0, 0);
        Assert.NotEqual(0, window);
        windows.Add(window);
        return window;
    }

    /// Shows without taking the focus, then lets Windows deliver what it posted.
    static void Show(nint window)
    {
        ShowWindow(window, 4 /* SW_SHOWNOACTIVATE */);
        while (PeekMessage(out var message, 0, 0, 0, 1)) DispatchMessage(in message);
    }

    static uint Affinity(nint window)
    {
        Assert.True(GetWindowDisplayAffinity(window, out var affinity));
        return affinity;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowDisplayAffinity(nint window, out uint affinity);
    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")] private static partial nint DispatchMessage(in Message message);
}
#endif
