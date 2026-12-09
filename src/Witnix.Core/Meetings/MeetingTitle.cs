namespace Witnix.Core.Meetings;

/// One visible top-level window of Teams. CallControls: it shows a call's controls now (Teams'
/// hang-up button, found by its element id, which is the same in every language). The main
/// window, the pre-join screen and the screen Teams leaves after a call have none.
public readonly record struct TeamsWindow(nint Handle, string Title, bool CallControls);

/// The Teams windows that are calls: those showing call controls. When none does, the last
/// ones keep counting until Teams' call audio closes (or the window does): a dialog in the
/// meeting (invite people, device settings) hides the controls for a while, and that is not
/// the end. A window that lost its controls while another has them (a call left for the
/// next one) no longer counts.
public sealed class TeamsCallWindows
{
    readonly HashSet<nint> calls = [];

    /// teamsStream: whether Teams has a call audio stream open (null: it could not be read).
    public IReadOnlyList<TeamsWindow> Update(IReadOnlyList<TeamsWindow> windows, bool? teamsStream)
    {
        if (teamsStream == false) calls.Clear();
        calls.IntersectWith(windows.Select(w => w.Handle));
        if (windows.Any(w => w.CallControls))
        {
            calls.Clear();
            calls.UnionWith(windows.Where(w => w.CallControls).Select(w => w.Handle));
        }
        return windows.Where(w => calls.Contains(w.Handle)).ToList();
    }
}

/// Meetings read from the titles of Teams' call windows. New Teams ends every title with the
/// organization, the signed-in account and the app:
///   main window: "Chat | Ana Souza | Contoso | me@contoso.com | Microsoft Teams"
///   call window: "Weekly sync | Contoso | me@contoso.com | Microsoft Teams"
/// Which window is a call comes from its controls, not from its title, so no word of Teams'
/// own (in the user's language) is needed. The meeting's subject may itself contain " | ";
/// the organization is learned from the other windows, so a subject that ends like one is kept.
public static class MeetingTitle
{
    /// The names of the meetings in the call windows, given all of Teams' windows.
    public static List<string> Meetings(IReadOnlyList<TeamsWindow> windows, IReadOnlySet<nint> callWindows)
    {
        var orgs = windows.Where(w => !callWindows.Contains(w.Handle))
            .Select(w => Split(w.Title))
            .Select(p => p.FindIndex(IsAccount) is var a and >= 1 ? p[a - 1] : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var w in windows)
        {
            if (!callWindows.Contains(w.Handle)) continue;
            var parts = Split(windows.FirstOrDefault(v => v.Handle != w.Handle && ViewOf(w.Title, v.Title)).Title ?? w.Title);
            var account = parts.FindIndex(IsAccount);
            var end = account >= 0 ? account : parts.Count;
            if (end > 1 && orgs.Contains(parts[end - 1])) end--;
            if (end == 0) continue;
            var name = Clean(string.Join(" | ", parts.Take(end)));
            if (name is not null) names.Add(name);
        }
        return names;
    }

    /// Whether two windows show the same meeting: the meeting's window and its compact view (Teams
    /// opens one, titled "Meeting compact view | " and the meeting window's title, in the user's
    /// language, when the meeting window is minimized; a new one each time).
    public static bool SameMeeting(string a, string b) => a == b ? Named(a) : ViewOf(a, b) || ViewOf(b, a);

    // a window whose title is another's after a prefix of its own; the other's title must name
    // something (a subject before the organization and the account), or every window would match
    static bool ViewOf(string view, string of) =>
        view.Length > of.Length + 3 && view.EndsWith(" | " + of, StringComparison.Ordinal) && Named(of);

    static bool Named(string title)
    {
        var parts = Split(title);
        var account = parts.FindIndex(IsAccount);
        return account < 0 ? parts.Count >= 1 : account >= 2;
    }

    static List<string> Split(string title) =>
        title.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Equals("Microsoft Teams", StringComparison.OrdinalIgnoreCase)
                        && !p.StartsWith("Microsoft Teams (", StringComparison.OrdinalIgnoreCase))
            .ToList();

    static bool IsAccount(string part) => part.Contains('@') && !part.Contains(' ');

    static string? Clean(string name)
    {
        // Teams' name for a call with people: only the English prefix is cut; in another
        // language the name keeps it ("Reunião com Ana Souza"), which still reads well
        foreach (var prefix in new[] { "Meeting with ", "Meeting in " })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) name = name[prefix.Length..];
        name = name.Trim(' ', '"', '“', '”');
        return name.Length == 0 ? null : name;
    }
}

/// The meeting name seen most often while recording: windows come and go (the share toolbar),
/// the meeting's own window stays.
public sealed class MeetingTitleTracker
{
    readonly Dictionary<string, int> seen = new(StringComparer.Ordinal);

    public void Sample(IReadOnlyList<TeamsWindow> windows, IReadOnlySet<nint> callWindows)
    {
        foreach (var name in MeetingTitle.Meetings(windows, callWindows))
            seen[name] = seen.GetValueOrDefault(name) + 1;
    }

    public string? Best => seen.Count == 0 ? null : seen.MaxBy(kv => kv.Value).Key;
}

/// Decides when an automatic recording's meeting gave way to another one, joined before the
/// first one's end was taken as the end (MeetingEndWatcher's grace). Then the recording should
/// end and a new one start: one recording per meeting. Another meeting is, held for `hold`
/// (a dialog in the meeting hides its controls for a moment):
/// - another window showing call controls while the recording's call window shows none (a window
///   of the same meeting, its compact view, is not another: MeetingTitle.SameMeeting);
/// - or call controls again after the call was left: its controls gone and Teams' call audio
///   closed for `hold` (a dialog or a moment's gap when the audio device changes does not do
///   that), when Teams reuses the same window for the next call.
public sealed class MeetingSwitchWatcher(nint callWindow, TimeSpan hold, string? callTitle = null)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(4);

    DateTime? since, leaving;
    bool left;

    /// teamsStream: whether Teams has a call audio stream open (null: it could not be read).
    public bool Update(IReadOnlyList<TeamsWindow> windows, bool? teamsStream, DateTime now)
    {
        var controls = windows.Any(w => w.CallControls);
        if (!controls && teamsStream == false)
        {
            leaving ??= now;
            if (now - leaving >= hold) left = true;
        }
        else leaving = null;
        bool Mine(TeamsWindow w) => w.Handle == callWindow || callTitle is not null && MeetingTitle.SameMeeting(w.Title, callTitle);
        var mine = windows.Any(w => Mine(w) && w.CallControls);
        var other = windows.Any(w => !Mine(w) && w.CallControls);
        if (!(other && !mine || left && controls))
        {
            since = null;
            return false;
        }
        since ??= now;
        return now - since >= hold;
    }

    /// The call window an automatic recording starts with: one showing call controls now.
    public static TeamsWindow? CallWindow(IReadOnlyList<TeamsWindow> windows) =>
        windows.FirstOrDefault(w => w.CallControls) is { Handle: not 0 } w ? w : null;
}

/// The Teams call a recording stopped in: it does not start another recording by itself. Teams
/// joined without the microphone counts as in a meeting only while it makes sound, and a quiet
/// stretch would otherwise read as the meeting over and the next voice as a new one. The call
/// is over, and the next one records, when it is left (Teams' call audio closed for `hold`), its
/// windows are gone, or another meeting shows call controls. Its windows are known by handle or
/// by title (MeetingTitle.SameMeeting: the compact view comes and goes).
public sealed class StoppedCall(TimeSpan hold)
{
    List<TeamsWindow> call = [];
    DateTime? leaving;

    /// While recording: the call windows now, kept for when it stops.
    public void Recording(IReadOnlyList<TeamsWindow> windows, IReadOnlySet<nint> callWindows)
    {
        call = windows.Where(w => callWindows.Contains(w.Handle)).ToList();
        leaving = null;
    }

    /// Idle: whether the call the last recording stopped in is still going on.
    public bool Holds(IReadOnlyList<TeamsWindow> windows, bool? teamsStream, DateTime now)
    {
        if (call.Count == 0) return false;
        bool Ours(TeamsWindow w) => call.Any(c => c.Handle == w.Handle || MeetingTitle.SameMeeting(w.Title, c.Title));
        if (teamsStream == false)
        {
            leaving ??= now;
            if (now - leaving >= hold) call = [];
        }
        else leaving = null;
        if (!windows.Any(Ours) || windows.Any(w => w.CallControls && !Ours(w))) call = [];
        return call.Count > 0;
    }
}
