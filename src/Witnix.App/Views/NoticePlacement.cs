using Avalonia;
using Avalonia.Platform;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// Where a notice goes: which screen, and which corner of its work area.
static class NoticePlacement
{
    public static Screen? ScreenFor(IReadOnlyList<Screen> all, Screen? primary, int chosen, (int X, int Y)? meetingAt)
    {
        var index = ScreenIndex(all.Select(s => s.Bounds).ToList(), all.ToList().IndexOf(primary!), chosen, meetingAt);
        return index is { } i ? all[i] : null;
    }

    /// The screen chosen in the settings (its position in the list); the meeting's; or one
    /// without the meeting, which is the one nobody sees when the meeting's screen is shared.
    /// With the meeting not found, or no other screen, the main one (or the meeting's).
    public static int? ScreenIndex(IReadOnlyList<PixelRect> screens, int primary, int chosen, (int X, int Y)? meetingAt)
    {
        if (screens.Count == 0) return null;
        if (chosen >= 0 && chosen < screens.Count) return chosen;
        var main = primary >= 0 ? primary : 0;
        var meeting = meetingAt is { } at ? Enumerable.Range(0, screens.Count).Where(i => screens[i].Contains(new PixelPoint(at.X, at.Y))).Select(i => (int?)i).FirstOrDefault() : null;
        if (chosen == UiSettings.OtherScreen && meeting is { } m)
        {
            // another screen than the meeting's: the main one if that is free, else the first
            if (main != m) return main;
            return Enumerable.Range(0, screens.Count).FirstOrDefault(i => i != m, m);
        }
        return meeting ?? main;
    }

    public static PixelPoint Corner(PixelRect area, PixelSize size, int margin, NoticeCorner corner)
    {
        var x = corner is NoticeCorner.BottomLeft or NoticeCorner.TopLeft ? area.X + margin : area.Right - size.Width - margin;
        var y = corner is NoticeCorner.TopLeft or NoticeCorner.TopRight ? area.Y + margin : area.Bottom - size.Height - margin;
        return new PixelPoint(x, y);
    }

    /// A place saved earlier, pushed inside the work area of the screen that shows most of it (over the
    /// taskbar too); null when none shows any of it (that monitor was disconnected). `size` is in device independent pixels.
    public static PixelPoint? Restore(IReadOnlyList<(PixelRect Bounds, PixelRect Area, double Scaling)> screens, PixelPoint saved, Size size)
    {
        PixelPoint? place = null;
        var most = 0.0;
        foreach (var (bounds, area, scaling) in screens)
        {
            var pixels = PixelSize.FromSize(size, scaling);
            var shown = bounds.Intersect(new PixelRect(saved, pixels));
            // the share of the bar, not the pixels: a 150% screen draws it bigger
            var covered = (double)shown.Width * shown.Height / ((double)pixels.Width * pixels.Height);
            if (covered <= most) continue;
            most = covered;
            place = new PixelPoint(Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - pixels.Width)),
                Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - pixels.Height)));
        }
        return place;
    }
}
