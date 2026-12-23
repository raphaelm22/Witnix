using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.Host;

/// "Delete only the audio": the tracks go, the rest of the recording stays.
sealed partial class HostCore
{
    /// Recordings whose tracks are being removed now: not to be queued or continued meanwhile.
    readonly HashSet<string> deletingAudio = new(StringComparer.OrdinalIgnoreCase);

    void RefuseWhileAudioGoes(string dir)
    {
        lock (deletingAudio)
            if (deletingAudio.Contains(Path.GetFullPath(dir)))
                throw new InvalidOperationException("The recording's audio is being deleted.");
    }

    /// To the Recycle Bin. A recording with a track that cannot go there keeps all of them.
    public DeleteResult DeleteAudio(IReadOnlyList<string> dirs)
    {
        var ask = new List<string>();
        long going = 0; // past the bin's quota together, Windows would purge without a word
        var result = DeleteEach(dirs, dir =>
        {
            if (!RemoveAudio(dir, files => RecycleBin.CanRecycle(files, ref going), RecycleBin.Recycle)) ask.Add(dir);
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
        var full = Path.GetFullPath(dir);
        // a start or a stop in progress ends first: a stop has cleared the state before it queues the job
        recordingGate.Wait();
        try
        {
            lock (deletingAudio) deletingAudio.Add(full);
        }
        finally
        {
            recordingGate.Release();
        }
        try
        {
            return RemoveMarkedAudio(dir, canRemove, remove);
        }
        finally
        {
            lock (deletingAudio) deletingAudio.Remove(full);
        }
    }

    bool RemoveMarkedAudio(string dir, Func<IReadOnlyList<string>, bool> canRemove, Func<string, bool> remove)
    {
        var folder = new RecordingFolder(dir);
        if (folder.LoadMetadata() is not { } metadata) throw new IOException("its metadata.json is missing or damaged");
        void RefuseIfNeeded()
        {
            if (folder.LoadMetadata() is not { IsOpen: false } || IsProcessing(dir)
                || string.Equals(dir, State.RecordingDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("its audio is still needed: it is being recorded or transcribed");
        }
        RefuseIfNeeded();

        // the whole meeting's track goes last: stopping halfway never leaves one side passing for it
        var combined = metadata.AudioFiles.GetValueOrDefault("combined") is { } stored ? RecordingFolder.FileNameOf(stored) : null;
        var files = RecordingStorage.AudioFiles(folder)
            .OrderBy(f => Path.GetFileName(f) is var name
                && (name.StartsWith("combined_audio.", StringComparison.OrdinalIgnoreCase) || string.Equals(name, combined, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (files.Count == 0) return true;
        if (!canRemove(files)) return false;
        Retrying(() => EnsureNotHeld(files)); // all of them or none
        RefuseIfNeeded(); // the checks above take a while

        // marked first: a crash halfway leaves a recording that says why audio is missing
        var (before, gone) = (metadata.AudioDeletedAt, metadata.AudioDeletedFiles);
        RecordingStore.Update(folder, m =>
        {
            m.AudioDeletedAt = DateTime.Now;
            m.AudioDeletedFiles = gone.Union(files.Select(f => Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase).ToList();
        });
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
            if (removed == 0) RecordingStore.Update(folder, m => (m.AudioDeletedAt, m.AudioDeletedFiles) = (before, gone));
        }
        HostLog.Write($"audio deleted: {folder.Name}");
        return true;
    }
}
