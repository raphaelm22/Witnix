using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Witnix.App;

/// The tray icon: Witnix's own, and while recording the same with a red dot in its corner.
static class TrayIcons
{
    static readonly Uri Ico = new("avares://Witnix/Assets/witnix.ico");

    /// Windows cuts tray tooltips at 127 characters.
    internal const int TipLength = 127;

    public static WindowIcon Idle()
    {
        if (OperatingSystem.IsMacOS()) return new WindowIcon(Glyph(44));
        using var s = AssetLoader.Open(Ico);
        return new WindowIcon(s);
    }

    public static WindowIcon Recording() => new(WithDot(64));

    /// The logo's shapes alone, in one color: the menu bar of macOS uses only the opacity.
    internal static RenderTargetBitmap Glyph(int size)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using var ctx = bitmap.CreateDrawingContext();
        var scale = size / 44.0;
        void Line(double x1, double y1, double x2, double y2, double width) =>
            ctx.DrawLine(new Pen(Brushes.Black, width * scale, lineCap: PenLineCap.Round), new Point(x1 * scale, y1 * scale), new Point(x2 * scale, y2 * scale));
        Line(4, 18, 4, 26, 3.4);
        Line(10, 13, 10, 31, 3.4);
        Line(16, 10, 22, 33, 4.4);
        Line(28, 10, 22, 33, 4.4);
        Line(34, 13, 34, 31, 3.4);
        Line(40, 18, 40, 26, 3.4);
        return bitmap;
    }

    internal static RenderTargetBitmap WithDot(int size)
    {
        using var s = AssetLoader.Open(Ico);
        using var logo = new Bitmap(s);
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            ctx.DrawImage(logo, new Rect(0, 0, size, size));
            // big enough to read at 16 px, with a ring that keeps it apart from the logo
            var r = size * 0.24;
            var c = new Point(size - r - size * 0.03, size - r - size * 0.03);
            ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#E5484D")), new Pen(Brushes.White, size * 0.06), c, r, r);
        }
        return bitmap;
    }

    /// "Witnix · Recording · Weekly sync · 12:34", the name shortened to fit.
    internal static string RecordingTip(string recording, string? meeting, string? elapsed)
    {
        var head = $"Witnix · {recording}";
        var tail = string.IsNullOrEmpty(elapsed) ? "" : $" · {elapsed}";
        if (string.IsNullOrWhiteSpace(meeting)) return head + tail;
        var room = TipLength - head.Length - tail.Length - 3;
        if (room < 8) return head + tail;
        var name = meeting.Length <= room ? meeting : meeting[..(room - 1)].TrimEnd() + "…";
        return $"{head} · {name}{tail}";
    }
}
