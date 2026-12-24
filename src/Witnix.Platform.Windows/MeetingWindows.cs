using System.Diagnostics;
using System.Runtime.InteropServices;
using Witnix.Core.Meetings;

namespace Witnix.Platform.Windows;

/// The visible top-level windows of Teams (new and classic): their titles, where the meeting's
/// name is, and whether each shows a call's controls. Read only: nothing is sent to the windows.
public static partial class MeetingWindows
{
    static readonly string[] TeamsProcesses = ["ms-teams", "Teams"];

    /// The id of Teams' hang-up button (an HTML id, exposed through UI Automation): only a window
    /// in a call has one, and it is the same in every language of Teams.
    const string HangUpId = "hangup-button";

    /// checkCalls: look for call controls (a UI Automation search of each window, ~0.1 s; done
    /// only while Teams has call audio open). Otherwise CallControls is false for every window.
    public static List<TeamsWindow> Teams(bool checkCalls) =>
        WindowsOf(TeamsProcesses).Select(w => new TeamsWindow(w.Item1, w.Item2, checkCalls && HasCallControls(w.Item1))).ToList();

    static List<(nint, string)> WindowsOf(string[] processes)
    {
        var pids = new HashSet<uint>();
        foreach (var name in processes)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) pids.Add((uint)p.Id);
        var found = new List<(nint, string)>();
        if (pids.Count == 0) return found;
        var handle = GCHandle.Alloc((pids, found));
        try
        {
            unsafe { EnumWindows(&Visit, GCHandle.ToIntPtr(handle)); }
        }
        finally
        {
            handle.Free();
        }
        return found;
    }

    /// The window of the meeting to take a screenshot of: a Teams call's, else a Zoom meeting's
    /// (the one the user is in when there are several). 0 when there is no meeting window.
    public static nint FindMeetingWindow()
    {
        var foreground = GetForegroundWindow();
        var calls = Teams(checkCalls: true).Where(w => w.CallControls).Select(w => w.Handle).ToList();
        if (calls.Count > 0) return calls.Contains(foreground) ? foreground : calls[0];
        // Zoom's meeting window has its own window class, the same in every language
        var zoom = WindowsOf(ZoomProcesses).Where(w => ClassOf(w.Item1) == ZoomMeetingClass).Select(w => w.Item1).ToList();
        return zoom.Contains(foreground) ? foreground : zoom.FirstOrDefault();
    }

    static string ClassOf(nint hwnd)
    {
        var buffer = new char[128];
        var read = GetClassNameW(hwnd, buffer, buffer.Length);
        return new string(buffer, 0, read);
    }

    static readonly string[] ZoomProcesses = ["Zoom"];
    const string ZoomMeetingClass = "ZPPTMainFrmWndClass";

    /// The middle of the meeting's window on the desktop, in pixels: the Teams window with this
    /// text in its title, else the window the user is in. Null when neither is found.
    public static (int X, int Y)? MeetingCenter(string? titleContains)
    {
        if (titleContains is { Length: > 0 } && Teams(checkCalls: false).FirstOrDefault(w => w.Title.Contains(titleContains, StringComparison.OrdinalIgnoreCase)) is { Handle: not 0 } teams
            && CenterOf(teams.Handle) is { } found)
            return found;
        var foreground = GetForegroundWindow();
        return foreground == 0 ? null : CenterOf(foreground);
    }

    static (int X, int Y)? CenterOf(nint hwnd) =>
        GetWindowRect(hwnd, out var r) && r.Right > r.Left ? ((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2) : null;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    static IUIAutomation? automation;
    static IUIAutomationCondition? hangUp;

    static bool HasCallControls(nint hwnd)
    {
        try
        {
            automation ??= (IUIAutomation)new CUIAutomation();
            hangUp ??= automation.CreatePropertyCondition(AutomationIdPropertyId, HangUpId);
            var window = automation.ElementFromHandle(hwnd);
            try
            {
                var button = window.FindFirst(TreeScopeDescendants, hangUp);
                if (button is null) return false;
                Marshal.ReleaseComObject(button);
                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(window);
            }
        }
        catch (COMException)
        {
            return false; // the window closed meanwhile
        }
    }

    const string MicrophoneId = "microphone-button";
    static IUIAutomationCondition? microphone;
    static readonly Dictionary<nint, IUIAutomationElement> muteButtons = [];
    static readonly Lock readingMute = new();
    static long searchAt;

    /// Whether these call windows are muted, by their microphone buttons as UI Automation says
    /// them now (MeetingMute.Overall); null when none is found. The elements are kept and read
    /// again, so that a call to this is cheap: they are searched for at most once a second. Those
    /// of windows not asked about are let go, all of them with no window. Null while a read on
    /// another thread is under way.
    public static MuteButton? ReadMuteButton(IReadOnlySet<nint> windows)
    {
        if (!readingMute.TryEnter()) return null;
        try
        {
            foreach (var gone in muteButtons.Keys.Where(w => !windows.Contains(w) || IsIconic(w)).ToList()) LetGo(gone);
            var search = Environment.TickCount64 >= searchAt;
            var buttons = new List<MuteButton>();
            foreach (var hwnd in windows)
            {
                if (IsIconic(hwnd)) continue;
                if (muteButtons.TryGetValue(hwnd, out var kept))
                {
                    if (Read(kept) is { } read)
                    {
                        buttons.Add(read);
                        continue;
                    }
                    LetGo(hwnd);
                }
                if (!search) continue;
                searchAt = Environment.TickCount64 + 1000;
                if (Find(hwnd) is not { } button) continue;
                if (Read(button) is { } found)
                {
                    muteButtons[hwnd] = button;
                    buttons.Add(found);
                }
                else Marshal.ReleaseComObject(button);
            }
            return MeetingMute.Overall(buttons);
        }
        finally
        {
            readingMute.Exit();
        }
    }

    static void LetGo(nint window)
    {
        if (muteButtons.Remove(window, out var button)) Marshal.ReleaseComObject(button);
    }

    static IUIAutomationElement? Find(nint hwnd)
    {
        try
        {
            automation ??= (IUIAutomation)new CUIAutomation();
            microphone ??= automation.CreatePropertyCondition(AutomationIdPropertyId, MicrophoneId);
            var window = automation.ElementFromHandle(hwnd);
            try
            {
                return window.FindFirst(TreeScopeDescendants, microphone);
            }
            finally
            {
                Marshal.ReleaseComObject(window);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null; // the window closed meanwhile; .NET gives some HRESULTs other types than COMException
        }
    }

    static MuteButton? Read(IUIAutomationElement button)
    {
        try
        {
            // without the pattern the toggle state reads as its default, which is "off"
            var toggle = button.GetCurrentPropertyValue(IsTogglePatternAvailablePropertyId) is true
                ? button.GetCurrentPropertyValue(ToggleStatePropertyId) as int?
                : null;
            return new MuteButton(button.GetCurrentPropertyValue(NamePropertyId) as string, toggle,
                button.GetCurrentPropertyValue(ItemStatusPropertyId) as string, button.GetCurrentPropertyValue(HelpTextPropertyId) as string);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null; // the element is gone
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [UnmanagedCallersOnly]
    static int Visit(nint hwnd, nint state)
    {
        var (pids, found) = ((HashSet<uint>, List<(nint, string)>))GCHandle.FromIntPtr(state).Target!;
        if (!IsWindowVisible(hwnd)) return 1;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (!pids.Contains(pid)) return 1;
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return 1;
        var buffer = new char[length + 1];
        var read = GetWindowTextW(hwnd, buffer, buffer.Length);
        if (read > 0) found.Add((hwnd, new string(buffer, 0, read)));
        return 1;
    }

    const int AutomationIdPropertyId = 30011; // UIA_AutomationIdPropertyId
    const int TreeScopeDescendants = 4;
    const int NamePropertyId = 30005, HelpTextPropertyId = 30013, ItemStatusPropertyId = 30026,
        IsTogglePatternAvailablePropertyId = 30041, ToggleStatePropertyId = 30086;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    class CUIAutomation;

    // IUIAutomation, up to the methods used (the slots before them keep the vtable in order)
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        IUIAutomationElement ElementFromHandle(nint hwnd);
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        void CreateTreeWalker();
        void get_ControlViewWalker();
        void get_ContentViewWalker();
        void get_RawViewWalker();
        void get_RawViewCondition();
        void get_ControlViewCondition();
        void get_ContentViewCondition();
        void CreateCacheRequest();
        void CreateTrueCondition();
        void CreateFalseCondition();
        IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
        void FindAll();
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValue(int propertyId);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationCondition;

    [LibraryImport("user32.dll")]
    private static unsafe partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameW(nint hwnd, [Out] char[] name, int max);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hwnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetWindowTextW(nint hwnd, [Out] char[] text, int max);
}
