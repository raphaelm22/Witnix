using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Witnix.Platform.Windows;

/// An app that plays (or can play) audio: its processes are captured together.
public sealed record AudioApp(string Name, IReadOnlyList<int> ProcessIds, bool Active);

/// Apps for per-app capture: those with an audio session on any output device, plus known call
/// apps that are running without one yet (Teams before a call starts). Grouped by name, so a
/// multi-process app is one entry. Port of the Python app's audio_session_monitor.
public static class AudioApps
{
    static readonly Dictionary<string, string> Friendly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ms-teams"] = "Microsoft Teams", ["teams"] = "Microsoft Teams",
        ["zoom"] = "Zoom", ["cpthost"] = "Zoom",
        ["webex"] = "Webex", ["ciscocollabhost"] = "Webex",
        ["slack"] = "Slack", ["discord"] = "Discord", ["skype"] = "Skype",
        ["chrome"] = "Google Chrome", ["msedge"] = "Microsoft Edge", ["firefox"] = "Firefox", ["brave"] = "Brave",
        ["spotify"] = "Spotify", ["vlc"] = "VLC",
    };

    static readonly string[] KnownCallApps = ["ms-teams", "Teams", "Zoom", "CiscoCollabHost", "webex", "slack", "Discord"];

    /// Call apps exclude their call audio from per-app capture (a Windows opt-out): for them the
    /// whole-system capture is the one that works.
    public static readonly HashSet<string> ConferencingApps = ["Microsoft Teams", "Zoom", "Webex", "Slack", "Discord", "Skype"];

    public static List<AudioApp> List()
    {
        var self = Environment.ProcessId;
        var byName = new Dictionary<string, (HashSet<int> Pids, bool Active)>(StringComparer.OrdinalIgnoreCase);
        void Add(int pid, bool active)
        {
            if (pid == 0 || pid == self) return;
            var name = NameOf(pid);
            if (name is null) return;
            var e = byName.TryGetValue(name, out var v) ? v : ([], false);
            e.Pids.Add(pid);
            byName[name] = (e.Pids, e.Active || active);
        }

        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        using var s = sessions[i];
                        if (s.IsSystemSoundsSession) continue;
                        Add((int)s.GetProcessID, s.State == AudioSessionState.AudioSessionStateActive);
                    }
                }
                catch (System.Runtime.InteropServices.COMException) { /* a device that went away */ }
            }
        }
        foreach (var exe in KnownCallApps)
            foreach (var p in Process.GetProcessesByName(exe))
                using (p) Add(p.Id, false);

        return byName.Select(kv => new AudioApp(kv.Key, kv.Value.Pids.Order().ToList(), kv.Value.Active))
            .OrderByDescending(a => a.Active).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string? NameOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (Friendly.TryGetValue(p.ProcessName, out var friendly)) return friendly;
            try
            {
                var description = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return null; // exited
        }
    }
}
