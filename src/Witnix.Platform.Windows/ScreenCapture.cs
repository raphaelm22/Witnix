using System.Runtime.InteropServices;

namespace Witnix.Platform.Windows;

/// A picture of a window (the meeting) or of a region of the screen, as raw pixels. Read only:
/// nothing is sent to any window.
public static partial class ScreenCapture
{
    /// Pixels in B, G, R, A order (A is 255), Width * 4 bytes a row, top row first.
    public sealed record Shot(int Width, int Height, byte[] Bgra);

    /// A region of the screen, in desktop pixels (a monitor's bounds, for the whole screen).
    public static Shot? CaptureRegion(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        var screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            return Draw(screen, width, height, (memory, _) => BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020 | 0x40000000)); // + CAPTUREBLT: layered windows come too
        }
        finally
        {
            ReleaseDC(0, screen);
        }
    }

    /// One window, as it looks (not what is over it, when it can draw itself); null if it is
    /// minimized or gone. The shadow around it is left out.
    public static unsafe Shot? CaptureWindow(nint window)
    {
        if (window == 0 || IsIconic(window) || !GetWindowRect(window, out var outer)) return null;
        var (width, height) = (outer.Right - outer.Left, outer.Bottom - outer.Top);
        if (width <= 0 || height <= 0) return null;
        var screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            // PW_RENDERFULLCONTENT: a browser-based window (Teams) draws itself too
            var shot = Draw(screen, width, height, (memory, _) => PrintWindow(window, memory, 2));
            if (shot is null || Blank(shot)) shot = CaptureRegion(outer.Left, outer.Top, width, height); // what is on screen
            if (shot is null) return null;
            Rect frame;
            return DwmGetWindowAttribute(window, 9 /* extended frame bounds: without the shadow */, &frame, (uint)sizeof(Rect)) == 0
                ? Crop(shot, frame.Left - outer.Left, frame.Top - outer.Top, frame.Right - frame.Left, frame.Bottom - frame.Top)
                : shot;
        }
        finally
        {
            ReleaseDC(0, screen);
        }
    }

    static unsafe Shot? Draw(nint screen, int width, int height, Func<nint, nint, bool> paint)
    {
        var memory = CreateCompatibleDC(screen);
        var info = new BitmapInfo { Size = (uint)sizeof(BitmapInfo), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(screen, &info, 0, out var bits, 0, 0);
        try
        {
            if (memory == 0 || bitmap == 0 || bits == 0) return null;
            var old = SelectObject(memory, bitmap);
            var ok = paint(memory, bits);
            SelectObject(memory, old);
            if (!ok) return null;
            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return new Shot(width, height, pixels);
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
        }
    }

    /// All black: a window that did not draw itself into the picture.
    static bool Blank(Shot shot)
    {
        for (var i = 0; i < shot.Bgra.Length; i += 4 * 61)
            if (shot.Bgra[i] != 0 || shot.Bgra[i + 1] != 0 || shot.Bgra[i + 2] != 0) return false;
        return true;
    }

    static Shot Crop(Shot shot, int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, shot.Width - 1);
        y = Math.Clamp(y, 0, shot.Height - 1);
        width = Math.Clamp(width, 1, shot.Width - x);
        height = Math.Clamp(height, 1, shot.Height - y);
        if (x == 0 && y == 0 && width == shot.Width && height == shot.Height) return shot;
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(shot.Bgra, ((y + row) * shot.Width + x) * 4, pixels, row * width * 4, width * 4);
        return new Shot(width, height, pixels);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorUsed, ColorImportant;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint window, nint dc, uint flags);
    [LibraryImport("dwmapi.dll")] private static unsafe partial int DwmGetWindowAttribute(nint window, uint attribute, Rect* value, uint size);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static unsafe partial nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dest, int x, int y, int w, int h, nint source, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
