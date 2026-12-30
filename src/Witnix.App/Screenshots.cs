using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;

namespace Witnix.App;

/// The pictures of a recording's notes, its screenshots and what was pasted: files in its
/// "screenshots" folder. Each is saved under a new name; what comes back is its path in the
/// recording's folder, with "/" (what the notes' Markdown holds): screenshots/screenshot_20261211_101530.png.
public static class Screenshots
{
    public const string Folder = "screenshots";

    public static string Save(string recordingDirectory, Native.ScreenCapture.Shot shot) =>
        Add(recordingDirectory, "screenshot", ".png", path => WritePng(shot, path));

    /// A picture that was pasted.
    public static string Save(string recordingDirectory, Bitmap picture) =>
        Add(recordingDirectory, "picture", ".png", path => picture.Save(path, new PngBitmapEncoderOptions()));

    /// A copy of a picture's file, as it is.
    public static string Copy(string recordingDirectory, string file) =>
        Add(recordingDirectory, "picture", Path.GetExtension(file).ToLowerInvariant(), path => File.Copy(file, path));

    /// The kinds of file the notes can show.
    public static bool IsPicture(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";

    static string Add(string recordingDirectory, string kind, string extension, Action<string> write)
    {
        var folder = Directory.CreateDirectory(Path.Combine(recordingDirectory, Folder)).FullName;
        var name = $"{kind}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var file = name + extension;
        for (var n = 2; File.Exists(Path.Combine(folder, file)); n++) file = $"{name}_{n}{extension}"; // two in a second
        write(Path.Combine(folder, file));
        return $"{Folder}/{file}";
    }

    public static void WritePng(Native.ScreenCapture.Shot shot, string path)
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
