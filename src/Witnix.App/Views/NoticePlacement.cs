using Avalonia;
using Avalonia.Platform;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// Where a notice goes: which screen, and which corner of its work area.
static class NoticePlacement
{
    /// The screen chosen in the settings (its position in the list), else the one the meeting is
    /// on, else the main one.
    public static Screen? ScreenFor(IReadOnlyList<Screen> all, Screen? primary, int chosen, (int X, int Y)? meetingAt)
    {
        if (chosen >= 0 && chosen < all.Count) return all[chosen];
        if (meetingAt is { } at && all.FirstOrDefault(s => s.Bounds.Contains(new PixelPoint(at.X, at.Y))) is { } meeting) return meeting;
        return primary ?? all.FirstOrDefault();
    }

    public static PixelPoint Corner(PixelRect area, PixelSize size, int margin, NoticeCorner corner)
    {
        var x = corner is NoticeCorner.BottomLeft or NoticeCorner.TopLeft ? area.X + margin : area.Right - size.Width - margin;
        var y = corner is NoticeCorner.TopLeft or NoticeCorner.TopRight ? area.Y + margin : area.Bottom - size.Height - margin;
        return new PixelPoint(x, y);
    }
}
