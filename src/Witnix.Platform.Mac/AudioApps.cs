using Witnix.Core.Meetings;

namespace Witnix.Platform.Mac;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// Audio devices through Core Audio. Ids are the devices' UIDs, stable across restarts.
public static class AudioDevices
{
    public static List<AudioDevice> Microphones() => List(capture: true);
    public static List<AudioDevice> Outputs() => List(capture: false);

    static List<AudioDevice> List(bool capture) =>
        Native.List(Native.Devices(capture ? 1 : 0), e => new AudioDevice(e.Text("id"), e.Text("name"), e.Flag("default")));
}

/// A process known to Core Audio, with the app it belongs to and what it uses now.
sealed record AudioProcess(int Pid, string Bundle, string Name, bool Input, bool Output, List<string> Inputs, List<string> Outputs)
{
    public static List<AudioProcess> All() => Native.List(Native.AudioProcesses(), e => new AudioProcess(
        e.GetProperty("pid").GetInt32(), e.Text("bundle"), e.Text("name"), e.Flag("input"), e.Flag("output"), e.Texts("inputs"), e.Texts("outputs")));
}

/// An app that plays (or can play) audio: its processes are captured together.
public sealed record AudioApp(string Name, IReadOnlyList<int> ProcessIds, bool Active);

/// Apps for per-app capture: those Core Audio knows, the ones playing first. Grouped by app, so
/// a browser and its helpers are one entry.
public static class AudioApps
{
    /// On Windows, call apps hide their audio from per-app capture; a process tap gets it.
    public static readonly HashSet<string> ConferencingApps = [];

    public static List<AudioApp> List() => AudioProcess.All()
        .Where(p => !p.Bundle.StartsWith(AppPackage.BundleId, StringComparison.Ordinal))
        .GroupBy(p => MeetingApps.Name(p.Bundle, packaged: true) ?? p.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new AudioApp(g.Key, g.Select(p => p.Pid).Distinct().Order().ToList(), g.Any(p => p.Output)))
        .OrderByDescending(a => a.Active).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}

/// The audio devices a meeting app is using now. Read only: nothing is captured.
public static class AppAudioDevices
{
    /// The ids of the devices the app (a MeetingApps name) is capturing from or playing on;
    /// null when that could not be read.
    public static List<string>? InUse(string app, bool capture)
    {
        // no process at all is Core Audio not answering: Witnix itself is one
        if (AudioProcess.All() is not { Count: > 0 } all) return null;
        return all.Where(p => (capture ? p.Input : p.Output) && MeetingApps.Name(p.Bundle, packaged: true) == app)
            .SelectMany(p => capture ? p.Inputs : p.Outputs).Distinct().ToList();
    }

    /// macOS' default device, or null when there is none. It has no separate one for calls.
    public static string? Default(bool capture) => Native.Take(Native.DefaultDevice(capture ? 1 : 0));

    public static string? DefaultForCalls(bool capture) => Default(capture);

    /// A microphone for the log: its name; an id that is gone comes back as it is.
    public static string Describe(string id) => AudioDevices.Microphones().FirstOrDefault(d => d.Id == id)?.Name ?? id;

    /// The device a recording of the app's meeting should use now: the one in use (the current
    /// one while the app still uses it), else the default.
    public static string? ForMeeting(string app, bool capture, string? current)
    {
        var used = InUse(app, capture) ?? [];
        if (current is not null && used.Contains(current)) return current;
        return used.FirstOrDefault() ?? Default(capture);
    }
}

/// Which apps use the microphone now, from Core Audio's list of processes.
public static class MicUsageReader
{
    /// Keys are bundle ids, as a Store app's package name is on Windows.
    public static List<MicUsage> Read() => AudioProcess.All().Where(p => p.Input)
        .Select(p => p.Bundle).Distinct()
        .Select(b => new MicUsage(b, Packaged: true, LastUsedStart: 1, LastUsedStop: 0)).ToList();
}

/// Teams' audio right now: whether one of its processes is playing. macOS has no meter per app,
/// so an open stream counts as sound; a meeting still needs its call window (MeetingPresence).
public static class TeamsAudio
{
    public static (bool? Stream, bool Playing) State()
    {
        var open = AudioProcess.All().Any(p => p.Output && MeetingApps.Name(p.Bundle, packaged: true) == MeetingPresence.Teams);
        return (open, open);
    }
}
