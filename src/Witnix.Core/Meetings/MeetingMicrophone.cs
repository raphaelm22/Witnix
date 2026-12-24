namespace Witnix.Core.Meetings;

/// Whether a Teams call has begun, for automatic recording: a window shows the call's controls,
/// or call audio has been open for a while with no window recognized. The "ready to join?" screen
/// has neither, however long it stays: recording there would have Witnix on the microphone
/// before Teams.
public sealed class TeamsCallBegun(TimeSpan unrecognized)
{
    public static readonly TimeSpan DefaultUnrecognized = TimeSpan.FromSeconds(20);

    DateTime? open;
    bool none; // the last reading there was said no stream

    /// teamsStream: whether Teams has a call audio stream open (null: it could not be read, which
    /// counts as open unless the last reading said there was none).
    public bool Update(bool callWindow, bool? teamsStream, DateTime now)
    {
        if (teamsStream is { } read) none = !read;
        if (none) open = null;
        else open ??= now;
        return callWindow || now - open >= unrecognized;
    }
}

/// Which microphone may be open for a meeting: the one the app holds, once it has held it for a
/// while, and no longer than it holds it. The app gets every device first, and none is ever
/// opened because the app has none. A device given before is given back after `again` only:
/// the app had it first already.
public sealed class MeetingMicRule(TimeSpan hold, TimeSpan again)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan DefaultAgain = TimeSpan.FromSeconds(1);
    /// How long a reading that fails leaves all as it was. After that the app holds nothing: on a
    /// computer with a device that always fails, it would never be seen to let go.
    public static readonly TimeSpan UnreadLimit = TimeSpan.FromSeconds(2);

    readonly HashSet<string> given = new(StringComparer.Ordinal);
    readonly Dictionary<string, DateTime> since = new(StringComparer.Ordinal);
    string? current;
    DateTime? unread;

    /// The app holds a device, not yet for long enough.
    public bool Waiting => current is null && since.Count > 0;

    /// held: the devices the app is capturing from now; null when that could not be read.
    /// Returns the one to capture, or null.
    public string? Update(IReadOnlyList<string>? held, DateTime now)
    {
        if (held is not null) unread = null;
        else if (now - (unread ??= now) < UnreadLimit) return current;
        else held = [];
        foreach (var gone in since.Keys.Where(d => !held.Contains(d)).ToList()) since.Remove(gone);
        foreach (var device in held) since.TryAdd(device, now);
        if (current is not null && since.ContainsKey(current)) return current;
        current = held.FirstOrDefault(d => now - since[d] >= (given.Contains(d) ? again : hold));
        if (current is not null) given.Add(current);
        return current;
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

    // names that say what the button would do, in English and Portuguese: no other reading
    static readonly string[] TurnsOn = ["Unmute", "Desativar mudo", "Desativar o mudo", "Ativar microfone", "Ativar o microfone", "Ativar som", "Ativar o som"];
    static readonly string[] TurnsOff = ["Mute", "Ativar mudo", "Ativar o mudo", "Desativar microfone", "Desativar o microfone", "Desativar som", "Desativar o som"];

    /// By the button's name, when it is an action. Any other name (a state such as "Mudo",
    /// another language) and the toggle, whose "on" may be live or muted, were not verified in a
    /// real meeting: taken the wrong way they would silence the user while they speak, so they
    /// are unknown (null), and logged by who reads the button.
    public static bool? Muted(MuteButton button) =>
        Says(TurnsOn, button.Name) ? true : Says(TurnsOff, button.Name) ? false : null;

    /// The one of several call windows' buttons that speaks for all (two calls, one on hold):
    /// muted only when every one of them says muted. Null when there is none.
    public static MuteButton? Overall(IReadOnlyList<MuteButton> buttons) =>
        buttons.Count == 0 ? null : buttons.OrderBy(b => Muted(b) switch { false => 0, null => 1, true => 2 }).First();

    static bool Says(string[] actions, string? name) =>
        name is not null && actions.Any(a => name.StartsWith(a, StringComparison.OrdinalIgnoreCase));

    public bool? Update(bool? reading, DateTime now)
    {
        if (reading is not null) (last, at) = (reading, now);
        else if (now - at > hold) last = null;
        return last;
    }
}
