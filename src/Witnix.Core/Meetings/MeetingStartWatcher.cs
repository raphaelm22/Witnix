namespace Witnix.Core.Meetings;

/// Decides when a meeting started, for automatic recording: one of the chosen apps has held the
/// microphone for `hold` (a moment's use, such as a device test, does not count). It fires once
/// per meeting: after it fires, and whenever a recording is in progress, it waits until the
/// chosen apps have been off the microphone for `hold` before it can fire again. So stopping a
/// recording by hand in the middle of a call does not start a new one.
public sealed class MeetingStartWatcher(TimeSpan hold)
{
    public static readonly TimeSpan DefaultHold = TimeSpan.FromSeconds(4);

    DateTime? heldSince;
    DateTime? releasedSince;
    bool waitForRelease;

    /// Feeds the apps on the microphone now; returns the app whose meeting started, or null.
    public string? Update(IReadOnlySet<string> appsUsingMic, IReadOnlyList<string> chosen, DateTime now)
    {
        var app = chosen.FirstOrDefault(appsUsingMic.Contains);
        if (app is null)
        {
            heldSince = null;
            releasedSince ??= now;
            if (now - releasedSince >= hold) waitForRelease = false;
            return null;
        }
        releasedSince = null;
        if (waitForRelease) return null;
        heldSince ??= now;
        if (now - heldSince < hold) return null;
        heldSince = null;
        waitForRelease = true;
        return app;
    }

    /// A recording is in progress (started by hand or automatically): the meeting going on now
    /// must not start another one.
    public void Recording()
    {
        waitForRelease = true;
        heldSince = null;
    }
}
