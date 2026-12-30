using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The live transcriptions: the one of the recording in progress, and those waiting for their job.
/// Lock: live protects the runs by recording; no other lock is taken under it. They are turned on
/// and off under recordingGate, so not during a start or a stop.
sealed class LiveRuns(SemaphoreSlim recordingGate, Func<AppSettings> settings, Func<WorkerSupervisor?> worker,
    Func<RecordingSession?> session, Func<HostState> state, Action<Func<HostState, HostState>> update, Action<LiveUpdate> publish)
{
    AppSettings Settings => settings();
    WorkerSupervisor? Worker => worker();

    readonly Dictionary<string, LiveTranscription> live = new(StringComparer.OrdinalIgnoreCase);

    /// The live transcription of a recording, handed to its job once (null when there was none).
    public LiveTranscription? TakeLive(string dir)
    {
        lock (live)
        {
            if (!live.Remove(dir, out var l)) return null;
            return l;
        }
    }

    internal void AddLive(string dir, LiveTranscription run)
    {
        lock (live) live[dir] = run;
    }

    /// Live transcription of the recording in progress, on or off. On: a run starts (or carries
    /// on from where an earlier one was turned off), catching up from the start of the recording.
    /// Off: the run stops at its next batch; what it produced still spares the job that work.
    public async Task SetLiveTranscriptionAsync(bool on)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session() is not { } recording) throw new InvalidOperationException("Nothing is being recorded.");
            var dir = recording.Folder.Directory;
            LiveTranscription? current;
            lock (live) live.TryGetValue(dir, out current);
            if (!on)
            {
                current?.Stop();
                update(s => s with { LiveTranscribing = false });
                return;
            }
            if (Worker is not { } w) throw new InvalidOperationException("Live transcription is not available.");
            if (current is { Stopped: false }) return;
            var resume = current?.Snapshot; // what a run that gave up had done counts too
            var run = new LiveTranscription(dir, recording.CaptureDirectory, recording.Offset, ct => w.AcquireAsync(ct),
                Settings.Transcription.Language, JobRunner.DeviceFor(Settings), resume, Settings.Transcription.Model,
                engine: Settings.Transcription.Engine);
            run.Updated += u => publish(u);
            _ = run.Running.ContinueWith(_ =>
            {
                if (run.Failed is not { } e) return;
                HostLog.Write("live transcription failed, the recording will be transcribed after Stop: " + e.Message);
                update(s => string.Equals(s.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase) ? s with { LiveTranscribing = false } : s);
            }, TaskScheduler.Default);
            lock (live) live[dir] = run;
            update(s => s with { LiveTranscribing = true });
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// Everything live transcription produced for the recording in progress.
    public LiveUpdate? CurrentLiveTranscript()
    {
        var dir = state().RecordingDirectory;
        if (dir is null) return null;
        LiveTranscription? run;
        lock (live) live.TryGetValue(dir, out run);
        return run is null ? null : new LiveUpdate(dir, 0, run.Result.Segments);
    }

    public LiveTranscription? Find(string dir)
    {
        lock (live) return live.GetValueOrDefault(dir);
    }

    public void Remove(string dir)
    {
        lock (live) live.Remove(dir);
    }
}
