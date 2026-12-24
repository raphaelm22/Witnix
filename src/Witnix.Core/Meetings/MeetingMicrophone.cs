namespace Witnix.Core.Meetings;

/// Whether a Teams call has begun, for automatic recording: a window shows the call's controls,
/// or call audio has been open for a while with no window recognized. The "ready to join?" screen
/// has neither, however long it stays: recording there would have Witnix on the microphone
/// before Teams.
public sealed class TeamsCallBegun(TimeSpan unrecognized)
{
    public static readonly TimeSpan DefaultUnrecognized = TimeSpan.FromSeconds(20);

    DateTime? open;

    /// teamsStream: whether Teams has a call audio stream open (null: it could not be read).
    public bool Update(bool callWindow, bool? teamsStream, DateTime now)
    {
        if (teamsStream == true) open ??= now;
        else if (teamsStream == false) open = null;
        return callWindow || teamsStream != false && now - open >= unrecognized;
    }
}

/// Which microphone may be open for a meeting: the one the app holds, once it has held it for a
/// while, and no longer than it holds it. The app gets every device first, and none is ever
/// opened because the app has none.
public sealed class MeetingMicRule(TimeSpan hold)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(3);

    readonly Dictionary<string, DateTime> since = new(StringComparer.Ordinal);
    string? current;

    /// held: the devices the app is capturing from now. Returns the one to capture, or null.
    public string? Update(IReadOnlyList<string> held, DateTime now)
    {
        foreach (var gone in since.Keys.Where(d => !held.Contains(d)).ToList()) since.Remove(gone);
        foreach (var device in held) since.TryAdd(device, now);
        if (current is not null && since.ContainsKey(current)) return current;
        return current = held.FirstOrDefault(d => now - since[d] >= hold);
    }
}

/// What UI Automation says of a call's microphone button.
public readonly record struct MuteButton(string? Name, int? ToggleState, string? ItemStatus, string? HelpText);

/// Whether the call is muted in the meeting app. A reading holds for a while when the button
/// goes away (minimized window, compact view, screen sharing); after that the state is unknown,
/// and an unknown state records as if live.
public sealed class MeetingMute(TimeSpan hold)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(10);

    bool? last;
    DateTime at;

    /// Only the English names are sure: they say what the button would do. Which property tells
    /// in the other languages, and whether the toggle's "on" is live or muted, was not verified
    /// in a real meeting yet: taken the wrong way it would silence the user while they speak, so
    /// it is unknown (null), and logged by who reads the button.
    public static bool? Muted(MuteButton button) =>
        button.Name?.StartsWith("Unmute", StringComparison.OrdinalIgnoreCase) == true ? true
        : button.Name?.StartsWith("Mute", StringComparison.OrdinalIgnoreCase) == true ? false
        : null;

    public bool? Update(bool? reading, DateTime now)
    {
        if (reading is not null) (last, at) = (reading, now);
        else if (now - at > hold) last = null;
        return last;
    }
}
