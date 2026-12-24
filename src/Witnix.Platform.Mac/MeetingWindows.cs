using System.Text.Json;
using Witnix.Core.Meetings;

namespace Witnix.Platform.Mac;

/// The windows of Teams: their titles, where the meeting's name is, and whether each shows a
/// call's controls. Read only. Needs the Accessibility permission; without it a meeting is still
/// seen by the microphone, only unnamed.
public static class MeetingWindows
{
    const string TeamsBundles = "com.microsoft.teams2\ncom.microsoft.teams";
    const string ZoomBundle = "us.zoom.xos";

    /// The id of Teams' hang-up button in its page, the same as on Windows and in every language.
    const string HangUpId = "hangup-button";

    /// checkCalls: look for call controls (a search through each window). Otherwise CallControls
    /// is false for every window.
    public static List<TeamsWindow> Teams(bool checkCalls) =>
        Windows(TeamsBundles, checkCalls ? HangUpId : null).Where(w => w.Title.Length > 0).ToList();

    /// Not read on macOS: the meeting's mute is unknown there, and the voice recorded.
    public static MuteButton? ReadMuteButton(IReadOnlySet<nint> windows) => null;

    static List<TeamsWindow> Windows(string bundles, string? callElement) =>
        Native.List(Native.AppWindows(bundles, callElement), e => new TeamsWindow((nint)e.GetProperty("id").GetUInt32(), e.Text("title"), e.Flag("call")));

    /// The window of the meeting to take a screenshot of: a Teams call's, else a Zoom meeting's
    /// (the one the user is in when there are several). 0 when there is no meeting window.
    public static nint FindMeetingWindow()
    {
        var front = Front()?.Id ?? 0;
        var calls = Teams(checkCalls: true).Where(w => w.CallControls).Select(w => w.Handle).ToList();
        if (calls.Count > 0) return calls.Contains(front) ? front : calls[0];
        // without Accessibility no call can be told apart: the Teams window in front of the others
        if (!Permissions.State().Accessibility && Windows(TeamsBundles, null).Select(w => w.Handle).ToList() is { Count: > 0 } teams)
            return teams.Contains(front) ? front : teams[0];
        // Zoom's main window is called "Zoom Workplace" (or "zoom.us"), the meeting's something else
        var zoom = Windows(ZoomBundle, null).Where(w => !w.Title.StartsWith("Zoom Workplace", StringComparison.OrdinalIgnoreCase) && !w.Title.StartsWith("zoom.us", StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Handle).ToList();
        return zoom.Contains(front) ? front : zoom.FirstOrDefault();
    }

    /// The middle of the meeting's window on the desktop, in points: the Teams window with this
    /// text in its title, else the window the user is in. Null when neither is found.
    public static (int X, int Y)? MeetingCenter(string? titleContains)
    {
        if (titleContains is { Length: > 0 } && Teams(checkCalls: false).FirstOrDefault(w => w.Title.Contains(titleContains, StringComparison.OrdinalIgnoreCase)) is { Handle: not 0 } teams
            && Native.WindowBounds((uint)teams.Handle, out var x, out var y, out var width, out var height) != 0)
            return ((int)(x + width / 2), (int)(y + height / 2));
        return Front()?.Center;
    }

    static (nint Id, (int X, int Y) Center)? Front()
    {
        if (Native.Take(Native.FrontWindow()) is not { } json) return null;
        using var doc = JsonDocument.Parse(json);
        double N(string name) => doc.RootElement.GetProperty(name).GetDouble();
        return ((nint)N("id"), ((int)(N("x") + N("width") / 2), (int)(N("y") + N("height") / 2)));
    }
}
