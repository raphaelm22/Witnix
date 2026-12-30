using System.Text.Json.Nodes;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Host;

/// The one place the Host writes metadata.json, folders.json, the transcript and the speaker names. A writer
/// changes its own part over what is on disk now, never over a copy read earlier, so what others wrote
/// meanwhile stays. The Host is the only process that writes (the app and the MCP server only read), so a
/// lock in it is enough. One lock for all of them: there is no order to get wrong. Never held over a call
/// to the Worker.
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

    /// Saves the transcript (with transcript.txt). Who read it to make this one does both
    /// inside Exclusive.
    public static void SaveTranscript(RecordingFolder folder, Transcript transcript)
    {
        lock (gate) folder.SaveTranscript(transcript);
    }

    /// Applies `change` to the transcript on disk and saves it. Throws when there is none, or
    /// it cannot be read.
    public static void EditTranscript(RecordingFolder folder, Action<Transcript> change)
    {
        lock (gate)
        {
            var transcript = folder.LoadTranscript() ?? throw new FileNotFoundException("The recording has no transcript.");
            change(transcript);
            folder.SaveTranscript(transcript);
        }
    }

    public static void WriteSpeakerNames(RecordingFolder folder, IReadOnlyDictionary<string, string> names)
    {
        lock (gate) folder.WriteSpeakerNames(names);
    }

    /// Adds a folder to folders.json; true when it was not there and now is. A file that cannot
    /// be understood is set aside first; one that cannot be read throws and stays as it is.
    public static bool AddFolder(string root, FolderPath folder)
    {
        var added = false;
        EditFolderList(root, (_, entries) =>
        {
            if (FolderList.Folders(entries).Contains(folder)) return;
            entries.Add((JsonNode)JsonValue.Create(folder.ToString())!);
            added = true;
        });
        return added;
    }

    /// Changes folders.json as it is on disk and saves it when something changed, with the same
    /// care as AddFolder. Throws when it cannot be read, set aside or written.
    public static void EditFolderList(string root, Action<JsonObject, JsonArray> edit)
    {
        var path = Path.Combine(root, FolderList.FileName);
        lock (gate)
        {
            var node = JsonFile.Read(path);
            var written = true;
            if (node is null || FolderList.Entries(node) is null)
            {
                if (File.Exists(path))
                {
                    JsonFile.BackupCorrupt(path);
                    if (File.Exists(path)) throw new IOException($"{FolderList.FileName} could not be set aside.");
                }
                node = new JsonObject { ["version"] = 1 };
                written = false;
            }
            var list = (JsonObject)node;
            var entries = FolderList.Entries(list)!;
            var before = written ? list.ToJsonString() : null;
            edit(list, entries);
            if (list.ToJsonString() != before && (written || entries.Count > 0)) JsonFile.Write(path, list);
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

    public static void Exclusive(Action action)
    {
        lock (gate) action();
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
