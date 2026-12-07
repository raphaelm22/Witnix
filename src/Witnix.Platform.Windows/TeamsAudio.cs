using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Witnix.Platform.Windows;

/// Teams' audio right now, on any output device. Stream: an active audio session of a Teams
/// process; in a call it stays active while nobody talks, and goes inactive when the call is
/// left. Playing: one of them with its peak above a whisper. Read only: nothing is captured.
public static class TeamsAudio
{
    static readonly string[] Processes = ["ms-teams", "Teams"];

    /// Peaks below this are silence (a stream kept open between sounds).
    const float Audible = 0.01f;

    /// Stream is null when the sessions could not be read.
    public static (bool? Stream, bool Playing) State()
    {
        var pids = new HashSet<uint>();
        foreach (var name in Processes)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) pids.Add((uint)p.Id);
        if (pids.Count == 0) return (false, false);
        bool stream = false, playing = false;
        try
        {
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
                            if (s.State != AudioSessionState.AudioSessionStateActive || !pids.Contains(s.GetProcessID)) continue;
                            stream = true;
                            if (s.AudioMeterInformation.MasterPeakValue >= Audible) playing = true;
                        }
                    }
                    catch (System.Runtime.InteropServices.COMException) { /* a device that went away */ }
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return (null, false);
        }
        return (stream, playing);
    }
}
