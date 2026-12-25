using System.Runtime.InteropServices;
using System.Text.Json;

namespace Witnix.Platform.Mac;

/// libwitnixmac.dylib (native/witnixmac.m). Strings it returns are freed here.
static unsafe partial class Native
{
    const string Lib = "witnixmac";

    /// Takes a string returned by the library: copies and frees it.
    public static string? Take(nint text)
    {
        if (text == 0) return null;
        try { return Marshal.PtrToStringUTF8(text); }
        finally { Free(text); }
    }

    /// A JSON list returned by the library, each element mapped.
    public static List<T> List<T>(nint json, Func<JsonElement, T> map)
    {
        using var doc = JsonDocument.Parse(Take(json) ?? "[]");
        return doc.RootElement.EnumerateArray().Select(map).ToList();
    }

    public static string Text(this JsonElement e, string name) => e.GetProperty(name).GetString() ?? "";
    public static bool Flag(this JsonElement e, string name) => e.GetProperty(name) is var v && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.Number && v.GetInt32() != 0);
    public static List<string> Texts(this JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(x => x.GetString() ?? "").ToList();

    [LibraryImport(Lib, EntryPoint = "wx_unified_title_bar")] public static partial void UnifiedTitleBar(nint window);
    [LibraryImport(Lib, EntryPoint = "wx_about")] public static partial void About();
    [LibraryImport(Lib, EntryPoint = "wx_reduce_motion")] public static partial int ReduceMotion();

    [LibraryImport(Lib, EntryPoint = "wx_free")] public static partial void Free(nint p);

    [LibraryImport(Lib, EntryPoint = "wx_devices")] public static partial nint Devices(int capture);
    [LibraryImport(Lib, EntryPoint = "wx_default_device")] public static partial nint DefaultDevice(int capture);
    [LibraryImport(Lib, EntryPoint = "wx_audio_processes")] public static partial nint AudioProcesses();

    [LibraryImport(Lib, EntryPoint = "wx_mic_access")] public static partial int MicAccess();
    [LibraryImport(Lib, EntryPoint = "wx_mic_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint MicOpen(string? uid, delegate* unmanaged<nint, float*, int, void> samples, nint context, out double rate, out nint openedUid, out nint name, out nint error);
    [LibraryImport(Lib, EntryPoint = "wx_tap_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint TapOpen(int[] pids, int count, string? uid, delegate* unmanaged<nint, float*, int, void> samples, nint context, out double rate, out nint error);
    [LibraryImport(Lib, EntryPoint = "wx_capture_rate_changed")] public static partial int CaptureRateChanged(nint capture);
    [LibraryImport(Lib, EntryPoint = "wx_capture_close")] public static partial void CaptureClose(nint capture);

    [LibraryImport(Lib, EntryPoint = "wx_player_open")]
    public static partial nint PlayerOpen(double rate, delegate* unmanaged<nint, float*, int, int> fill, delegate* unmanaged<nint, void> ended, nint context, out nint error);
    [LibraryImport(Lib, EntryPoint = "wx_player_close")] public static partial void PlayerClose(nint player);

    [LibraryImport(Lib, EntryPoint = "wx_app_windows", StringMarshalling = StringMarshalling.Utf8)] public static partial nint AppWindows(string bundleIds, string? callElement);
    [LibraryImport(Lib, EntryPoint = "wx_front_window")] public static partial nint FrontWindow();
    [LibraryImport(Lib, EntryPoint = "wx_window_bounds")] public static partial int WindowBounds(uint window, out double x, out double y, out double width, out double height);
    [LibraryImport(Lib, EntryPoint = "wx_screenshot")] public static partial nint Screenshot(uint window, double x, double y, out int width, out int height, out nint error);

    [LibraryImport(Lib, EntryPoint = "wx_permissions")] public static partial int Permissions();
    [LibraryImport(Lib, EntryPoint = "wx_request_accessibility")] public static partial int RequestAccessibility();

    [LibraryImport(Lib, EntryPoint = "wx_secret_get", StringMarshalling = StringMarshalling.Utf8)] public static partial int SecretGet(string name, out nint value);
    [LibraryImport(Lib, EntryPoint = "wx_secret_set", StringMarshalling = StringMarshalling.Utf8)] public static partial int SecretSet(string name, string value);
    [LibraryImport(Lib, EntryPoint = "wx_secret_delete", StringMarshalling = StringMarshalling.Utf8)] public static partial int SecretDelete(string name);
    [LibraryImport(Lib, EntryPoint = "wx_trash", StringMarshalling = StringMarshalling.Utf8)] public static partial int Trash(string path, out nint error);

    [LibraryImport(Lib, EntryPoint = "wx_hotkey_on")] public static partial int HotKeyOn(delegate* unmanaged<void> pressed);
    [LibraryImport(Lib, EntryPoint = "wx_hotkey_off")] public static partial void HotKeyOff();
}
