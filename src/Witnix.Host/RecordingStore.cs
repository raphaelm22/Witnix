using System.Text.Json.Nodes;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Host;

/// The one place the Host writes metadata.json and folders.json. A writer changes its own keys over what is on
/// disk now, never over a copy read earlier, so what others wrote meanwhile stays. The Host is
/// the only process that writes (the app and the MCP server only read), so a lock in it is enough.
static class RecordingStore
{
    static readonly Lock gate = new();

    /// Applies `change` to the metadata on disk and saves it. `fallback` is used when the file
    /// is missing or corrupt; without one, null is returned and nothing is written. Throws when
    /// the file is there but cannot be read: overwriting it would lose what it has.
    public static RecordingMetadata? Update(RecordingFolder folder, Action<RecordingMetadata> change, RecordingMetadata? fallback = null)
    {
        lock (gate)
        {
            if ((folder.LoadMetadata() ?? fallback) is not { } metadata) return null;
            change(metadata);
            folder.WriteMetadata(metadata);
            return metadata;
        }
    }

    /// Adds a folder to folders.json; true when it was not there and now is. A file that cannot
    /// be understood is set aside first; one that cannot be read throws and stays as it is.
    public static bool AddFolder(string root, FolderPath folder)
    {
        var path = Path.Combine(root, FolderList.FileName);
        lock (gate)
        {
            var node = JsonFile.Read(path);
            if (node is null || FolderList.Entries(node) is null)
            {
                if (File.Exists(path))
                {
                    JsonFile.BackupCorrupt(path);
                    if (File.Exists(path)) return false;
                }
                node = new JsonObject { ["version"] = 1 };
            }
            var entries = FolderList.Entries(node)!;
            if (FolderList.Folders(entries).Contains(folder)) return false;
            entries.Add((JsonNode)JsonValue.Create(folder.ToString())!);
            JsonFile.Write(path, node);
            return true;
        }
    }

    /// Takes folders out of folders.json. A file that cannot be understood stays as it is.
    public static void RemoveFolders(string root, IReadOnlyList<FolderPath> folders)
    {
        var path = Path.Combine(root, FolderList.FileName);
        lock (gate)
        {
            if (JsonFile.Read(path) is not { } node || FolderList.Entries(node) is not { } entries) return;
            var removed = 0;
            for (var i = entries.Count - 1; i >= 0; i--)
                if (FolderList.Folder(entries[i]) is { } f && folders.Contains(f))
                {
                    entries.RemoveAt(i);
                    removed++;
                }
            if (removed > 0) JsonFile.Write(path, node);
        }
    }

    /// Runs `action` with no update in progress (one in the middle would write into a folder
    /// that just left).
    public static T Exclusive<T>(Func<T> action)
    {
        lock (gate) return action();
    }

    /// Deletes metadata.json, not in the middle of an update (which would bring it back).
    public static void Delete(string directory)
    {
        var path = Path.Combine(directory, RecordingFolder.MetadataFile);
        lock (gate)
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
