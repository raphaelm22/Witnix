using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.Host;

/// "Delete only the audio": the tracks go, the rest of the recording stays.
sealed partial class HostCore
{
    /// To the Recycle Bin. A recording with a track that cannot go there keeps all of them.
    public DeleteResult DeleteAudio(IReadOnlyList<string> dirs)
    {
        var ask = new List<string>();
        var result = DeleteEach(dirs, dir =>
        {
            if (!RemoveAudio(dir, files => files.All(RecycleBin.CanRecycle), RecycleBin.Recycle)) ask.Add(dir);
        });
        return result with { NeedsConfirmation = ask };
    }

    /// For good: only for what the user confirmed as such.
    public DeleteResult DeleteAudioPermanently(IReadOnlyList<string> dirs) => DeleteEach(dirs, dir =>
        RemoveAudio(dir, _ => true, file =>
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
            return true;
        }));

    /// False when the tracks cannot be removed this way: then none was.
    bool RemoveAudio(string dir, Func<IReadOnlyList<string>, bool> canRemove, Func<string, bool> remove)
    {
        var folder = new RecordingFolder(dir);
        if (folder.LoadMetadata() is not { } metadata) throw new IOException("its metadata.json is missing or damaged");
        if (metadata.IsOpen || IsProcessing(dir)) throw new IOException("its audio is still needed: it is being recorded or transcribed");

        // the whole meeting's track goes last: stopping halfway never leaves one side passing for it
        var combined = Path.GetFileName(metadata.AudioFiles.GetValueOrDefault("combined"));
        var files = RecordingStorage.AudioFiles(folder)
            .OrderBy(f => Path.GetFileName(f) is var name
                && (name.StartsWith("combined_audio.", StringComparison.OrdinalIgnoreCase) || string.Equals(name, combined, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (files.Count == 0) return true;
        if (!canRemove(files)) return false;
        Retrying(() => EnsureNotHeld(files)); // all of them or none

        // marked first: a crash halfway leaves a recording that says why audio is missing
        var before = metadata.AudioDeletedAt;
        RecordingStore.Update(folder, m => m.AudioDeletedAt = DateTime.Now);
        var removed = 0;
        try
        {
            foreach (var file in files)
            {
                if (!Retrying(() => remove(file))) return false;
                removed++;
            }
        }
        finally
        {
            if (removed == 0) RecordingStore.Update(folder, m => m.AudioDeletedAt = before);
        }
        HostLog.Write($"audio deleted: {folder.Name}");
        return true;
    }
}
