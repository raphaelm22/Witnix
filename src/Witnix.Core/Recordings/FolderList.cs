using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Core.Recordings;

/// folders.json, in the recordings folder: {"version":1,"folders":["Clientes/Acme"]}. It only
/// keeps folders that exist, empty ones included; where a recording is, its metadata says.
public static class FolderList
{
    public const string FileName = "folders.json";

    /// The listed folders, none when there is no file. Null when it is there but cannot be read
    /// or understood: that is not an empty list. One try, as the UI thread reads this way.
    public static IReadOnlyList<FolderPath>? TryRead(string root)
    {
        var path = Path.Combine(root, FileName);
        try
        {
            var node = JsonFile.Read(path, retry: false);
            if (node is null) return File.Exists(path) ? null : [];
            return Entries(node) is { } entries ? Folders(entries) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// The "folders" array (a new one when the key is missing); null when the file is not a list.
    public static JsonArray? Entries(JsonNode node)
    {
        if (node is not JsonObject o) return null;
        try
        {
            if (!o.ContainsKey("folders")) o["folders"] = new JsonArray();
            return o["folders"] as JsonArray;
        }
        catch (ArgumentException) // a repeated key, found only when the object is first looked into
        {
            return null;
        }
    }

    public static IReadOnlyList<FolderPath> Folders(JsonArray entries) => entries.Select(Folder).OfType<FolderPath>().ToList();

    public static FolderPath? Folder(JsonNode? entry) =>
        entry is JsonValue v && v.TryGetValue<string>(out var s) ? FolderPath.Parse(s) : null;
}
