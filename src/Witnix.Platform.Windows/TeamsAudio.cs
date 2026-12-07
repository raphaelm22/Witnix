using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Witnix.Platform.Windows;

/// Whether Teams is playing sound right now: an active audio session of a Teams process, on any
/// output device, with its peak above a whisper. With a meeting window open, that is a call in
/// progress even when Teams does not use the microphone (a listen-only session, a webinar).
/// Read only: nothing is captured here.
public static class TeamsAudio
{
    static readonly string[] Processes = ["ms-teams", "Teams"];

    /// Peaks below this are silence (a stream kept open between sounds).
    const float Audible = 0.01f;

    public static bool Playing()
    {
        var pids = new HashSet<uint>();
        foreach (var name in Processes)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) pids.Add((uint)p.Id);
        if (pids.Count == 0) return false;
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
                            if (s.State == AudioSessionState.AudioSessionStateActive && pids.Contains(s.GetProcessID)
                                && s.AudioMeterInformation.MasterPeakValue >= Audible)
                                return true;
                        }
                    }
                    catch (System.Runtime.InteropServices.COMException) { /* a device that went away */ }
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
        return false;
    }
}
