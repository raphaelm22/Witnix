using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Witnix.Core.IO;

/// JSON files shared with the Python app. They are read as JsonNode and written back from the
/// same node, so fields this app does not know survive a round trip.
public static class JsonFile
{
    static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        // Python writes names as typed (ensure_ascii=False); keep accents readable in the file
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// The parsed file, or null when it is missing or unreadable. One try, as the UI thread
    /// reads this way; `retry` is for what goes on to save over the file (see Read).
    public static JsonNode? TryRead(string path, bool retry = false)
    {
        try
        {
            return Read(path, retry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// The parsed file, or null when it is missing or not JSON. Throws when it is there but
    /// cannot be read, for callers that must not take that as missing. `retry` waits up to about
    /// a second for a held file: not for the UI thread.
    public static JsonNode? Read(string path, bool retry = true)
    {
        try
        {
            return JsonNode.Parse(ReadText(path, retry));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    /// The file's text, waiting as Read does; throws when it is missing or cannot be read.
    internal static string ReadText(string path, bool retry)
    {
        string Text()
        {
            // sharing everything: a reader is never in the way of a writer's swap
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        return retry ? Retry.WhileHeld(Text) : Text();
    }

    public static void Write(string path, JsonNode node) =>
        AtomicFile.WriteAllText(path, node.ToJsonString(Indented));

    /// Moves an unreadable file aside as "<name>.bak" instead of overwriting it, as the Python app does.
    public static void BackupCorrupt(string path)
    {
        try
        {
            File.Move(path, path + ".bak", overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
