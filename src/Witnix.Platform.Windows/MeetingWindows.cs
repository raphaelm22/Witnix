using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Witnix.Platform.Windows;

/// The titles of the visible top-level windows of Teams (new and classic), where the meeting's
/// name is. Read only: nothing is sent to the windows.
public static partial class MeetingWindows
{
    static readonly string[] TeamsProcesses = ["ms-teams", "Teams"];

    public static List<string> TeamsTitles()
    {
        var pids = new HashSet<uint>();
        foreach (var name in TeamsProcesses)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) pids.Add((uint)p.Id);
        var titles = new List<string>();
        if (pids.Count == 0) return titles;
        var handle = GCHandle.Alloc((pids, titles));
        try
        {
            unsafe { EnumWindows(&Visit, GCHandle.ToIntPtr(handle)); }
        }
        finally
        {
            handle.Free();
        }
        return titles;
    }

    [UnmanagedCallersOnly]
    static int Visit(nint hwnd, nint state)
    {
        var (pids, titles) = ((HashSet<uint>, List<string>))GCHandle.FromIntPtr(state).Target!;
        if (!IsWindowVisible(hwnd)) return 1;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (!pids.Contains(pid)) return 1;
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return 1;
        var buffer = new char[length + 1];
        var read = GetWindowTextW(hwnd, buffer, buffer.Length);
        if (read > 0) titles.Add(new string(buffer, 0, read));
        return 1;
    }

    [LibraryImport("user32.dll")]
    private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextW(nint hwnd, [Out] char[] text, int max);
}
