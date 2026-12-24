using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// Recordings left open by a Host that died or a Stop that failed, finished from the tracks on
/// disk; and the continued parts the user discarded, never to be joined.
/// Lock: recordingGate (the recording's) covers discardedParts and each recording recovered.
/// What is taken under it: the locks of enqueue (deletingAudio, then the queue's and the state's).
sealed class RecordingRecovery(CancellationTokenSource exit, SemaphoreSlim recordingGate, Func<AppSettings> settings,
    Action<string> enqueue, Action<string> changed)
{
    AppSettings Settings => settings();

    /// Recordings the Host was writing when it died: their provisional metadata has no end.
    /// Listed before anything can start a recording, so that the list never holds a live one.
    List<string> InterruptedRecordings()
    {
        var found = new List<string>();
        string[] dirs;
        try
        {
            var root = Settings.Output.Directory;
            if (!Directory.Exists(root))
            {
                HostLog.Write($"the recordings folder is missing or cannot be reached, nothing to recover: {root}");
                return found;
            }
            dirs = Directory.GetDirectories(root, RecordingFolder.Prefix + "*");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write("recordings not listed, recovery is left for the next start: " + e.Message);
            return found;
        }
        foreach (var dir in dirs)
        {
            try
            {
                if (new RecordingFolder(dir).LoadMetadata() is { IsOpen: true }) found.Add(dir);
            }
            catch (Exception e)
            {
                HostLog.Write($"{Path.GetFileName(dir)} could not be read, recovery is left for the next start: {e.Message}");
            }
        }
        return found;
    }

    /// Set by tests to hold a recovery where it is.
    internal Action<RecordingFolder>? Recovering { get; set; }

    /// Lists the interrupted recordings now and recovers them in the background, so the pipe
    /// does not wait for any mixing. One at a time, each under the recording gate (a recording
    /// that starts meanwhile waits for at most one) and each failing on its own.
    public Task RecoverAsync()
    {
        var interrupted = InterruptedRecordings();
        return Task.Run(async () =>
        {
            foreach (var dir in interrupted)
            {
                if (exit.IsCancellationRequested) return;
                await recordingGate.WaitAsync();
                try
                {
                    var rec = new RecordingFolder(dir);
                    // deleted, or finished, while it waited its turn
                    if (rec.LoadMetadata() is not { IsOpen: true } meta) continue;
                    Recovering?.Invoke(rec);
                    FinishFromDisk(rec, meta);
                }
                catch (Exception e)
                {
                    HostLog.Write($"{Path.GetFileName(dir)} not recovered, left for the next start: {e.GetType().Name}: {e.Message}");
                    continue;
                }
                finally
                {
                    recordingGate.Release();
                }
                try
                {
                    changed(dir);
                }
                catch (Exception e)
                {
                    HostLog.Write($"{Path.GetFileName(dir)} recovered, but the change was not announced: {e.GetType().Name}: {e.Message}");
                }
            }
        });
    }

    /// Starts the jobs once the recovery is over, failed or not: no job would run until a restart.
    internal static async Task AfterRecoveryAsync(Task recovery, Func<Task> jobs)
    {
        try
        {
            await recovery;
        }
        catch (Exception e)
        {
            HostLog.Write($"recovery failed, the jobs run anyway: {e}");
        }
        await jobs();
    }

    /// Finishes an open recording from the tracks on disk, a continued part included: what
    /// recovery does after a crash. The caller holds the recording gate. Throws, leaving the
    /// recording open with its tracks, when the disk refuses.
    internal void FinishFromDisk(RecordingFolder rec, RecordingMetadata meta)
    {
        if (meta.IsContinuing)
        {
            RecoverPart(rec, meta);
            return;
        }
        var files = Audio.RecordingCapture.FinishTracks(rec.Directory);
        var duration = files.TryGetValue("combined", out var c) ? Audio.WavJoiner.Frames(c) / (double)Audio.AudioFile.SpeechRate : 0;
        var saved = RecordingStore.Update(rec, m =>
        {
            m.Stop(File.GetLastWriteTime(rec.Directory), duration, files);
            m.Node["recovered"] = true;
        });
        if (saved is not null && files.Count > 0 && !File.Exists(rec.PathOf(RecordingFolder.TranscriptFile))) enqueue(rec.Directory);
    }

    // for the run that could not write the mark; under recordingGate
    readonly HashSet<string> discardedParts = new(StringComparer.OrdinalIgnoreCase);

    public void MarkDiscarded(string partDir)
    {
        discardedParts.Add(partDir);
        try { File.WriteAllBytes(Path.Combine(partDir, FolderRemoval.DiscardedMark), []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the discard of {Path.GetFileName(partDir)} could not be noted on disk: {e.Message}");
        }
    }

    /// A continued part the Host was writing when it died: its tracks are mixed and joined as at
    /// Stop, and the new part queued. Without audio in it, the recording is as before it.
    internal void RecoverPart(RecordingFolder rec, Core.Recordings.RecordingMetadata meta)
    {
        var partDir = RecordingSession.PartDirectory(rec, meta.Parts.Count);
        if (discardedParts.Contains(partDir) || File.Exists(Path.Combine(partDir, FolderRemoval.DiscardedMark)))
        {
            RecordingSession.TryDelete(partDir);
            RecordingStore.Update(rec, m => m.DropPart());
            return;
        }
        var files = Audio.RecordingCapture.FinishTracks(partDir);
        KeepUnreadableTracks(rec, partDir, meta.Parts.Count);
        if (files.Count == 0)
        {
            RecordingSession.TryDelete(partDir);
            RecordingStore.Update(rec, m => m.DropPart());
            return;
        }
        if (RecordingSession.FinishPart(rec, partDir, files, File.GetLastWriteTime(files["combined"]), m => m.Node["recovered"] = true))
            enqueue(rec.Directory);
    }

    /// A part's folder is removed once joined: what could not be read in it moves out first.
    static void KeepUnreadableTracks(RecordingFolder rec, string partDir, int part)
    {
        foreach (var file in new[] { Audio.RecordingCapture.MicFile, Audio.RecordingCapture.Mic1RawFile, Audio.RecordingCapture.Mic2RawFile, Audio.RecordingCapture.SystemFile })
        {
            var path = Path.Combine(partDir, file);
            if (!File.Exists(path) || Audio.RecordingCapture.IsTrack(path)) continue;
            var kept = rec.PathOf($"part_{part}_{file}");
            for (var n = 2; File.Exists(kept); n++) kept = rec.PathOf($"part_{part}_{n}_{file}");
            File.Move(path, kept);
        }
    }

    /// A new part takes the folder of one discarded before.
    public void Forget(string partDir) => discardedParts.Remove(partDir);
}
