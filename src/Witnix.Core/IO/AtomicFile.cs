using System.Text;

namespace Witnix.Core.IO;

/// Writes through a temp file and a rename, so a crash mid-write never leaves a truncated
/// file behind. Same scheme as the Python app's atomic_io (path + ".tmp", then replace). The
/// temp name is fixed: concurrent writers of one file must take turns.
public static class AtomicFile
{
    static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAllText(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, Utf8NoBom);
        Replace(tmp, path);
    }

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        Replace(tmp, path);
    }

    // Windows refuses the swap while a reader (the app, a scanner, a sync client) has the file
    // open: it is let go of in a moment
    static void Replace(string tmp, string path) => Retry.WhileHeld(() =>
    {
        File.Move(tmp, path, overwrite: true);
        return true;
    });
}
