using Witnix.Audio;
using Witnix.Contracts;

namespace Witnix.Host;

/// Transcription while recording (#139 in the Python app): every 10 s, the Worker transcribes the
/// speech that has settled in the growing track files. After Stop only the tail is left, so the
/// transcript is ready seconds after Stop instead of minutes. Any failure just turns it off for
/// this recording: the job then transcribes everything, as it would without it.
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

    public string RecordingDirectory { get; }
    public Task Running { get; }

    /// New segments, as they arrive (on a thread pool thread).
    public event Action<LiveUpdate>? Updated;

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
    public sealed record Progress(IReadOnlyList<TranscriptSegment> Segments, long DoneUntil, float Peak);

    public Progress Snapshot
    {
        get { lock (segments) return new Progress(segments.ToList(), doneUntil, peak); }
    }

    readonly string captureDirectory;
    readonly double offset;

    /// captureDirectory: where the tracks grow (a continued part's folder); offset: where they
    /// start in the recording, so the segments carry the recording's times. DoneUntil stays in
    /// the tracks' own samples. resumeFrom: an earlier run's progress on the same recording
    /// (turned off, then on again), so nothing is transcribed twice.
    public LiveTranscription(string recordingDirectory, string captureDirectory, double offset,
        Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, Progress? resumeFrom = null,
        string? whisperModel = null)
    {
        RecordingDirectory = recordingDirectory;
        this.captureDirectory = captureDirectory;
        this.offset = offset;
        if (resumeFrom is not null)
        {
            segments.AddRange(resumeFrom.Segments);
            doneUntil = resumeFrom.DoneUntil;
            peak = resumeFrom.Peak;
        }
        Running = Task.Run(() => LoopAsync(worker, language, device, whisperModel));
    }

    public LiveTranscription(string recordingDirectory, Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device,
        string? whisperModel = null)
        : this(recordingDirectory, recordingDirectory, 0, worker, language, device, null, whisperModel)
    {
    }

    async Task LoopAsync(Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, string? whisperModel)
    {
        using var tick = new PeriodicTimer(Poll);
        try
        {
            while (await tick.WaitForNextTickAsync(stop.Token))
            {
                using var lease = await worker(stop.Token);
                var api = lease.Api;
                var status = await api.GetModelsStatusAsync(device, whisperModel, stop.Token);
                if (!status.TranscriptionReady) continue; // not downloaded yet: the job will do it all
                var mics = new[] { RecordingCapture.MicFile, RecordingCapture.Mic1RawFile, RecordingCapture.Mic2RawFile }
                    .Select(f => Path.Combine(captureDirectory, f)).Where(File.Exists).ToList();
                var system = Path.Combine(captureDirectory, RecordingCapture.SystemFile);
                var r = await api.LiveTranscribeAsync(new LiveRequest(mics, File.Exists(system) ? system : null, doneUntil, peak, language, device, whisperModel), stop.Token);
                var added = offset == 0 ? r.Segments : r.Segments.Select(s => s with { Start = s.Start + offset, End = s.End + offset }).ToList();
                int from;
                lock (segments)
                {
                    from = segments.Count;
                    segments.AddRange(added);
                    doneUntil = r.DoneUntil;
                    peak = r.Peak;
                }
                if (added.Count > 0) Updated?.Invoke(new LiveUpdate(RecordingDirectory, from, added));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            Failed = e;
        }
    }

    /// At Stop: no new step starts and the one in flight stops at its next batch. A step cut
    /// short is not applied, so the result stays consistent with DoneUntil.
    public void Stop() => stop.Cancel();
}
