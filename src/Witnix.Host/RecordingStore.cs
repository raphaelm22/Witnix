using Witnix.Core.Recordings;

namespace Witnix.Host;

/// The one place the Host writes metadata.json. A writer changes its own keys over what is on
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
