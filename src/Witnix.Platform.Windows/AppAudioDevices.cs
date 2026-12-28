using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Witnix.Platform.Windows;

/// The audio devices a meeting app is using now: those with an active audio session of one of
/// its processes (the microphone it captures from, the output it plays the call on). Read
/// only: nothing is captured.
public static class AppAudioDevices
{
    // processes of the meeting apps, by MeetingApps name
    static readonly Dictionary<string, string[]> Processes = new(StringComparer.Ordinal)
    {
        ["Microsoft Teams"] = ["ms-teams", "Teams"],
        ["Zoom"] = ["Zoom", "CptHost"],
        ["Webex"] = ["webex", "CiscoCollabHost"],
        ["Slack"] = ["slack"],
    };

    /// The ids of the devices the app has an active session on (microphones when capture is
    /// true, outputs otherwise); empty when it has none, null when it could not be read.
    public static List<string>? InUse(string app, bool capture)
    {
        var pids = new HashSet<uint>();
        foreach (var name in Processes.GetValueOrDefault(app, []))
            foreach (var p in Process.GetProcessesByName(name))
                using (p) pids.Add((uint)p.Id);
        var ids = new List<string>();
        var failed = false;
        if (pids.Count == 0) return ids;
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var device in e.EnumerateAudioEndPoints(capture ? DataFlow.Capture : DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    try
                    {
                        var sessions = device.AudioSessionManager.Sessions;
                        for (var i = 0; i < sessions.Count; i++)
                        {
                            using var s = sessions[i];
                            if (s.State == AudioSessionState.AudioSessionStateActive && pids.Contains(s.GetProcessID))
                            {
                                ids.Add(device.ID);
                                break;
                            }
                        }
                    }
                    catch (COMException) { failed = true; /* a device that went away */ }
                }
            }
        }
        catch (COMException) { failed = true; }
        // what was found stands; nothing found by a reading that failed says nothing
        return failed && ids.Count == 0 ? null : ids;
    }

    /// Windows' default device for calls (what a meeting app uses when set to "default"), or
    /// null when there is none.
    public static string? DefaultForCalls(bool capture) => Default(capture, Role.Communications);

    /// A microphone for the log: its name, and whether it is muted or at volume zero in Windows,
    /// which silences it for every app. Only reads; an id that is gone comes back as it is.
    public static string Describe(string id)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDevice(id);
            var volume = d.AudioEndpointVolume;
            return d.FriendlyName + (volume.Mute ? " (muted in Windows)" : volume.MasterVolumeLevelScalar < 0.01f ? " (volume at zero)" : "");
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException)
        {
            return id;
        }
    }

    /// Windows' default device, or null when there is none.
    public static string? Default(bool capture, Role role = Role.Multimedia)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDefaultAudioEndpoint(capture ? DataFlow.Capture : DataFlow.Render, role);
            return d.ID;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// The device a recording of the app's meeting should use now: the one in use now (the
    /// current one while the app still uses it, so two sessions do not make it flip), else
    /// Windows' default for calls.
    public static string? ForMeeting(string app, bool capture, string? current)
    {
        var used = InUse(app, capture) ?? [];
        if (current is not null && used.Contains(current)) return current;
        return used.FirstOrDefault() ?? DefaultForCalls(capture);
    }
}
