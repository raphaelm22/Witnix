using System.Text;

namespace Witnix.Core.IO;

/// Writes into a file that already exists, keeping the file itself. A crash mid-write can leave it
/// truncated, so AtomicFile is the one to use wherever a new file may take the old one's place.
public static class InPlaceFile
{
    public static void WriteAllText(string path, string text)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        // Open, not Create: the file must be there, and is never made anew
        using var stream = Retry.WhileHeld(() => new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read));
        stream.Write(bytes);
        stream.SetLength(bytes.Length);
        stream.Flush(flushToDisk: true);
    }
}
