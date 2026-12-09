using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Witnix.App.Theming;

namespace Witnix.App;

/// The app's line icons as bitmaps, for menus that cannot hold a control (the tray's).
static class MenuIcons
{
    public static Bitmap Render(string name, IBrush brush, int size = 32)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(size / 24.0, size / 24.0)))
        {
            if (Themes.Icon(name + ".Fill") is { } fill) ctx.DrawGeometry(brush, null, fill);
            if (Themes.Icon(name) is { } line)
                ctx.DrawGeometry(null, new Pen(brush, 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
        }
        return bitmap;
    }
}
