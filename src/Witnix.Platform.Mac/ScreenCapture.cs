using System.Runtime.InteropServices;

namespace Witnix.Platform.Mac;

/// A picture of a window (the meeting) or of a screen, as raw pixels, through ScreenCaptureKit.
public static class ScreenCapture
{
    /// Pixels in B, G, R, A order (A is 255), Width * 4 bytes a row, top row first.
    public sealed record Shot(int Width, int Height, byte[] Bgra);

    /// The screen this region (a monitor's bounds) is on.
    public static Shot? CaptureRegion(int x, int y, int width, int height) =>
        width <= 0 || height <= 0 ? null : Take(0, x + width / 2.0, y + height / 2.0);

    /// One window, as it looks, even with others over it.
    public static Shot? CaptureWindow(nint window) => window == 0 ? null : Take((uint)window, 0, 0);

    /// Throws with macOS' reason, the missing permission among them.
    static Shot Take(uint window, double x, double y)
    {
        var pixels = Native.Screenshot(window, x, y, out var width, out var height, out var error);
        if (pixels == 0) throw new InvalidOperationException(Native.Take(error) ?? "The picture could not be taken.");
        try
        {
            var bgra = new byte[width * height * 4];
            Marshal.Copy(pixels, bgra, 0, bgra.Length);
            return new Shot(width, height, bgra);
        }
        finally
        {
            Native.Free(pixels);
        }
    }
}
