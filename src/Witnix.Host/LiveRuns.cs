using System.Globalization;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The live transcriptions: the one of the recording in progress, and those waiting for their job.
/// Lock: live protects the runs by recording; no other lock is taken under it. They are turned on
/// and off under recordingGate, so not during a start or a stop.
sealed class LiveRuns(SemaphoreSlim recordingGate, Func<AppSettings> settings, Func<WorkerSupervisor?> worker,
    Func<RecordingSession?> session, Func<HostState> state, Action<Func<HostState, HostState>> update, Action<LiveUpdate> publish,
    LiveTranscription.Fetch fetch)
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

    /// Tests do not wait 10 s for a step.
    internal TimeSpan? Poll { get; set; }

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
            // what a run that gave up had done counts too, when it was on these tracks
            var resume = current?.CaptureDirectory == recording.CaptureDirectory ? current.Snapshot : null;
            var engine = LiveDraft.Writes(Settings.Transcription.LiveEngine, Settings.Transcription.Engine, OperatingSystem.IsMacOS());
            var app = Settings.Ui.Language ?? CultureInfo.CurrentUICulture.Name;
            var root = Settings.Output.Directory;
            var run = new LiveTranscription(dir, recording.CaptureDirectory, recording.Offset, ct => w.AcquireAsync(ct),
                Settings.Transcription.Language, JobRunner.DeviceFor(Settings), resume, Settings.Transcription.Model, Poll,
                engine, () => LightEngine.FirstGuess(TextLanguages(root), app), fetch);
            run.Updated += u => publish(u);
            run.Changed += () => ShowRun(run);
            _ = run.Running.ContinueWith(_ =>
            {
                if (run.Failed is not { } e) return;
                HostLog.Write("live transcription failed, the recording will be transcribed after Stop: " + e.Message);
                update(s => Same(s.RecordingDirectory, dir) ? s with { LiveTranscribing = false, LiveDownload = null, LiveProblem = e.Message, LiveDownloadFailed = run.DownloadFailed } : s);
            }, TaskScheduler.Default);
            lock (live) live[dir] = run;
            update(s => s with { LiveTranscribing = true, LiveDraft = run.Draft, LiveProblem = null });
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
        return run is null ? null : new LiveUpdate(dir, 0, run.Result.Segments, run.Draft);
    }

    /// No final text is coming for a stopped recording: a draft held for it is saved. Whisper's
    /// live text stays in memory, for a job asked for later.
    public void KeepDraft(string dir)
    {
        if (Find(dir) is not { Light: true } run) return;
        try
        {
            if (Drafts.Save(run)) HostLog.Write($"the draft of {Path.GetFileName(dir)} was saved");
            Remove(dir);
        }
        // whatever is wrong with the files, the job loop that asks for this goes on
        catch (Exception e)
        {
            HostLog.Write($"the draft of {Path.GetFileName(dir)} was not saved: {e.Message}");
        }
    }

    /// The draft held for a stopped recording, until its final text is saved.
    public LiveUpdate? Draft(string dir) =>
        !Same(dir, state().RecordingDirectory) && Find(dir) is { Light: true } run ? new LiveUpdate(dir, 0, run.Result.Segments, Draft: true) : null;

    void ShowRun(LiveTranscription run) => update(s => Same(s.RecordingDirectory, run.RecordingDirectory)
        ? s with { LiveDraft = run.Draft, LiveDownload = run.Download } : s);

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// The languages of the recordings' final texts, newest first, read as far as they are asked for.
    static IEnumerable<string> TextLanguages(string root) => !Directory.Exists(root) ? []
        : Directory.GetDirectories(root, RecordingFolder.Prefix + "*")
            .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(d => new RecordingFolder(d).ReadFinalTranscript()?.Language ?? "");

    public LiveTranscription? Find(string dir)
    {
        lock (live) return live.GetValueOrDefault(dir);
    }

    public void Remove(string dir)
    {
        lock (live) live.Remove(dir);
    }
}
