using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using Witnix.Platform.Windows;

namespace Witnix.App;

/// Screenshots of a recording: PNG files in its "screenshots" folder.
public static class Screenshots
{
    public const string Folder = "screenshots";

    /// Takes the picture and saves it in the recording's folder; returns its path there, with
    /// "/" (what the notes' Markdown holds): screenshots/screenshot_20261211_101530.png.
    public static string Save(string recordingDirectory, ScreenCapture.Shot shot)
    {
        var folder = Directory.CreateDirectory(Path.Combine(recordingDirectory, Folder)).FullName;
        var name = $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}";
        var file = name + ".png";
        for (var n = 2; File.Exists(Path.Combine(folder, file)); n++) file = $"{name}_{n}.png"; // two in a second
        WritePng(shot, Path.Combine(folder, file));
        return $"{Folder}/{file}";
    }

    public static void WritePng(ScreenCapture.Shot shot, string path)
    {
        using var bitmap = new WriteableBitmap(new PixelSize(shot.Width, shot.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var frame = bitmap.Lock())
        {
            for (var y = 0; y < shot.Height; y++)
                Marshal.Copy(shot.Bgra, y * shot.Width * 4, frame.Address + y * frame.RowBytes, shot.Width * 4);
        }
        bitmap.Save(path, new PngBitmapEncoderOptions());
    }
}
