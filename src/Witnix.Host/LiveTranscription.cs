using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// Transcription while recording (#139 in the Python app): every 10 s, the Worker transcribes the
/// speech that has settled in the growing track files. After Stop only the tail is left, so the
/// transcript is ready seconds after Stop instead of minutes. Losing the Worker does not end it;
/// any other failure turns it off for this recording: the job then transcribes what it left.
/// It is turned on by hand (a button, or the MCP server on the user's behalf), since it keeps
/// the Worker and its models in memory for the whole meeting; turned on late, the first step
/// catches up from the start of the recording.
sealed class LiveTranscription
{
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(10);

    readonly CancellationTokenSource stop = new();
    readonly List<TranscriptSegment> segments = [];
    long doneUntil;
    float peak;
    double? cutAt;
    bool light;
    // the language the light engine detected, for the steps that follow
    string? detected;
    // it could not tell the language: what follows is Whisper's
    bool unsure;

    public string RecordingDirectory { get; }
    public Task Running { get; }

    /// New segments, as they arrive (on a thread pool thread).
    public event Action<LiveUpdate>? Updated;

    /// What it has transcribed, it did with the light engine.
    public bool Light
    {
        get { lock (segments) return light; }
    }

    public Exception? Failed { get; private set; }

    public bool Stopped => stop.IsCancellationRequested || Running.IsCompleted;

    /// Segments transcribed so far, and the sample up to which they cover the recording.
    public (IReadOnlyList<TranscriptSegment> Segments, long DoneUntil) Result
    {
        get
        {
            lock (segments)
                return cutAt is { } at
                    ? (segments.Where(s => s.Start < offset + at).ToList(), Math.Min(doneUntil, (long)(at * AudioFile.SpeechRate)))
                    : (segments.ToList(), doneUntil);
        }
    }

    /// The tracks were cut to `seconds` at Stop: what was transcribed past that is left out.
    public void CutAt(double seconds)
    {
        lock (segments) cutAt = seconds;
    }

    /// Where a run stopped, for the next one to carry on from.
    public sealed record Progress(IReadOnlyList<TranscriptSegment> Segments, long DoneUntil, float Peak, bool Light = false, string? Language = null,
        bool LanguageUnsure = false);

    public Progress Snapshot
    {
        get { lock (segments) return new Progress(segments.ToList(), doneUntil, peak, light, detected, unsure); }
    }

    readonly string captureDirectory;
    readonly double offset;
    readonly TimeSpan poll;

    /// captureDirectory: where the tracks grow (a continued part's folder); offset: where they
    /// start in the recording, so the segments carry the recording's times. DoneUntil stays in
    /// the tracks' own samples. resumeFrom: an earlier run's progress on the same recording
    /// (turned off, then on again), so nothing is transcribed twice.
    public LiveTranscription(string recordingDirectory, string captureDirectory, double offset,
        Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, Progress? resumeFrom = null,
        string? whisperModel = null, TimeSpan? poll = null,
        TranscriptionEngine engine = TranscriptionEngine.Whisper)
    {
        this.poll = poll ?? Poll;
        RecordingDirectory = recordingDirectory;
        this.captureDirectory = captureDirectory;
        this.offset = offset;
        if (resumeFrom is not null)
        {
            segments.AddRange(resumeFrom.Segments);
            doneUntil = resumeFrom.DoneUntil;
            peak = resumeFrom.Peak;
            light = resumeFrom.Light;
            detected = resumeFrom.Language;
            unsure = resumeFrom.LanguageUnsure;
        }
        Running = Task.Run(() => LoopAsync(worker, language, device, whisperModel, engine));
    }

    public LiveTranscription(string recordingDirectory, Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device,
        string? whisperModel = null)
        : this(recordingDirectory, recordingDirectory, 0, worker, language, device, null, whisperModel)
    {
    }

    /// Losses of the Worker in a row before giving up: one is what a cancelled job costs.
    const int MaxLosses = 3;

    async Task LoopAsync(Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, string? whisperModel,
        TranscriptionEngine engine)
    {
        using var tick = new PeriodicTimer(poll);
        var losses = 0;
        try
        {
            while (await tick.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    await StepAsync(worker, language, device, whisperModel, engine);
                    losses = 0;
                }
                // the next step asks for another Worker and goes on from DoneUntil
                catch (Exception e) when (!stop.IsCancellationRequested && IsLoss(e) && ++losses < MaxLosses)
                {
                    HostLog.Write("live transcription: the Worker was lost, carrying on: " + e.Message);
                }
            }
        }
        // stopped: the step in flight is not applied, whether it was cancelled or its Worker was lost
        catch (Exception e) when (stop.IsCancellationRequested && IsLoss(e)) { }
        catch (Exception e)
        {
            Failed = e;
        }
    }

    static bool IsLoss(Exception e) => e is WorkerLostException or OperationCanceledException || WorkerLostException.Is(e);

    async Task StepAsync(Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, string? whisperModel,
        TranscriptionEngine engine)
    {
        using var lease = await worker(stop.Token);
        var api = lease.Api;
        // unsure of the language is of no matter once one was chosen (live turned off and on again)
        var due = unsure && language is null ? TranscriptionEngine.Whisper : engine;
        var status = await api.GetModelsStatusAsync(device, whisperModel, due, language ?? detected, stop.Token);
        if (!status.TranscriptionReady) return; // not downloaded yet: the job will do it all
        var mics = new[] { RecordingCapture.MicFile, RecordingCapture.Mic1RawFile, RecordingCapture.Mic2RawFile }
            .Select(f => Path.Combine(captureDirectory, f)).Where(File.Exists).ToList();
        var system = Path.Combine(captureDirectory, RecordingCapture.SystemFile);
        var r = await api.LiveTranscribeAsync(new LiveRequest(mics, File.Exists(system) ? system : null, doneUntil, peak, language ?? detected, device,
            whisperModel, status.Engine), stop.Token);
        var added = offset == 0 ? r.Segments : r.Segments.Select(s => s with { Start = s.Start + offset, End = s.End + offset }).ToList();
        int from;
        lock (segments)
        {
            from = segments.Count;
            segments.AddRange(added);
            doneUntil = r.DoneUntil;
            peak = r.Peak;
            detected ??= r.Language;
            unsure |= r.LanguageUnsure;
            light |= status.Engine == TranscriptionEngine.Light && added.Count > 0;
        }
        if (added.Count > 0) Updated?.Invoke(new LiveUpdate(RecordingDirectory, from, added));
    }

    /// At Stop: no new step starts and the one in flight stops at its next batch. A step cut
    /// short is not applied, so the result stays consistent with DoneUntil.
    public void Stop() => stop.Cancel();
}
