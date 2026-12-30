using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// Deleting recordings or only their audio, and queueing them: the two must not cross.
/// Lock: deletingAudio protects the recordings whose tracks are going. Order: recordingGate (the
/// recording's) before deletingAudio; under deletingAudio, the queue's lock. Recordings are
/// recycled under RecordingStore's lock. promptsGate (cancelling a deleted recording's prompt) is
/// taken while holding none of these.
sealed class RecordingDeletion(Func<AppSettings> settings, JobQueue queue, Func<HostState> state, Action publish,
    Func<JobRunner?> runner, SemaphoreSlim recordingGate, MeetingPrompts prompts, Func<string, bool> stopPending, Action<string> changed)
{
    AppSettings Settings => settings();

    /// The Windows Recycle Bin, set by Program; tests never reach it.
    internal IRecycleBin RecycleBin { get; set; } = new NoRecycleBin();

    public void Enqueue(string dir, bool? bestQuality = null)
    {
        lock (deletingAudio)
        {
            RefuseWhileAudioGoes(dir);
            // it would replace the transcript of the whole meeting with that of what is left
            if (new RecordingFolder(dir).AudioDeleted(retry: true))
                throw new InvalidOperationException("The recording's audio was deleted: restore it from the Recycle Bin to transcribe it again.");
            // its tracks are not mixed yet (a stop that failed is still to be run again)
            if (stopPending(dir) || new RecordingFolder(dir).ReadMetadata(retry: true) is { IsOpen: true })
                throw new InvalidOperationException("The recording is not saved yet: it can be transcribed once it is.");
            // before it is queued, so that the job reads it; null leaves what was asked before. The
            // job under way has read it already: written now, it would only be stale
            if (bestQuality is { } best && !string.Equals(state().CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase))
                RecordingStore.Update(new RecordingFolder(dir), m => m.BestQuality = best);
            queue.Enqueue(dir);
        }
        publish();
    }

    /// Queued or being transcribed.
    public bool IsProcessing(string dir) =>
        string.Equals(state().CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase)
        || queue.Snapshot().Contains(dir, StringComparer.OrdinalIgnoreCase);

    /// To the Recycle Bin, the whole folder as it is, so that restoring it brings the recording back.
    public DeleteResult Delete(IReadOnlyList<string> dirs)
    {
        var ask = new List<string>();
        long going = 0; // past the bin's quota together, Windows would purge without a word
        var result = DeleteEach(dirs, dir =>
        {
            if (Directory.Exists(dir) && !RecycleBin.CanRecycle([dir], ref going)) { ask.Add(dir); return; }
            var gone = !Directory.Exists(dir);
            if (gone) queue.Complete(dir);
            else WithJobStopped(dir, () => gone = FolderRemoval.Retrying(() => RecordingStore.Exclusive(() => RecycleBin.Recycle(dir))));
            if (gone) HostLog.Write($"recording deleted: {Path.GetFileName(dir)}");
            else ask.Add(dir);
        });
        return result with { NeedsConfirmation = ask };
    }

    /// For good: only for what the user confirmed as such.
    public DeleteResult DeletePermanently(IReadOnlyList<string> dirs) => DeleteEach(dirs, dir =>
    {
        // nothing goes while something holds a file: the recording stays whole
        WithJobStopped(dir, () =>
        {
            if (Directory.Exists(dir)) FolderRemoval.Retrying(() => FolderRemoval.EnsureNotHeld(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)));
            FolderRemoval.DeleteFolder(dir);
            return true;
        });
        HostLog.Write($"recording deleted for good: {Path.GetFileName(dir)}");
    });

    /// One that fails is reported and the others go on.
    DeleteResult DeleteEach(IReadOnlyList<string> dirs, Action<string> delete)
    {
        var errors = new List<string>();
        foreach (var dir in dirs)
        {
            if (string.Equals(dir, state().RecordingDirectory, StringComparison.OrdinalIgnoreCase)) continue; // still recording
            if (!IsRecordingFolder(dir))
            {
                HostLog.Write($"refused to delete {dir}: not a recording folder");
                errors.Add($"{dir}: not a recording folder");
                continue;
            }
            try { delete(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                HostLog.Write($"could not delete {Path.GetFileName(dir)}: {e.Message}");
                errors.Add($"{Path.GetFileName(dir)}: {e.Message}");
            }
            changed(dir); // gone or not, the list shows what is on disk
        }
        publish();
        return new([], errors);
    }

    /// Deleting takes only a recording's folder, directly inside the recordings one.
    bool IsRecordingFolder(string dir) =>
        Path.IsPathFullyQualified(dir)
        && Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) is var full
        && Path.GetFileName(full).StartsWith(RecordingFolder.Prefix, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Settings.Output.Directory)), StringComparison.OrdinalIgnoreCase);

    /// Runs `delete` with the recording's job cancelled and off the queue. Unless it says the
    /// folder is gone, a job that was running or waiting goes back to the queue.
    internal void WithJobStopped(string dir, Func<bool> delete)
    {
        var queued = queue.Snapshot().Contains(dir, StringComparer.OrdinalIgnoreCase);
        if (string.Equals(dir, state().CurrentJob?.RecordingDirectory, StringComparison.OrdinalIgnoreCase)) runner()?.CancelCurrent();
        // only what is queued: a removal the queue remembers would outlive a delete that fails
        if (queued) queue.Complete(dir);
        prompts.CancelPrompt(dir);
        prompts.DismissPromptAsk(dir);
        var gone = false;
        try
        {
            gone = delete();
            // and what only the file has, when it could not be read yet
            if (gone) queue.Complete(dir);
        }
        finally
        {
            if (!gone && queued) queue.Enqueue(dir);
        }
    }

    /// Recordings whose tracks are being removed now: not to be queued or continued meanwhile.
    readonly HashSet<string> deletingAudio = new(StringComparer.OrdinalIgnoreCase);

    public void RefuseWhileAudioGoes(string dir)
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
                || string.Equals(dir, state().RecordingDirectory, StringComparison.OrdinalIgnoreCase))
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
        FolderRemoval.Retrying(() => FolderRemoval.EnsureNotHeld(files)); // all of them or none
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
                if (!FolderRemoval.Retrying(() => remove(file))) return false;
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
