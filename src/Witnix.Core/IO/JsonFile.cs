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

    /// The parsed file, or null when it is missing or unreadable.
    public static JsonNode? TryRead(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
