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
    // the light engine is the one writing, text or not yet
    bool drafting;
    // the language of the light engine's text: chosen, told by a check, or the guess it starts in
    string? spoken;
    bool confirmed;
    int checks;
    // the next update says that what was sent before is gone
    bool startsOver;
    volatile WorkerProgress? download;

    public string RecordingDirectory { get; }
    /// Where the tracks grow (a continued part's folder), and where they start in the recording.
    public string CaptureDirectory { get; }
    public double Offset { get; }
    public Task Running { get; }

    /// New segments, as they arrive (on a thread pool thread).
    public event Action<LiveUpdate>? Updated;

    /// Draft or Download changed (on a thread pool thread).
    public event Action? Changed;

    /// Downloads the light engine's model for `language` (null: detect), reporting how far it is.
    public delegate Task Fetch(IWorkerApi api, Device device, string? whisperModel, string? language, Action<WorkerProgress> report,
        CancellationToken ct);

    /// What it has transcribed, it did with the light engine.
    public bool Light
    {
        get { lock (segments) return light; }
    }

    /// Its text is a draft: the light engine's.
    public bool Draft
    {
        get { lock (segments) return drafting || light; }
    }

    /// The model being downloaded before the first step, and how far.
    public WorkerProgress? Download => download;

    /// Whether the light engine's text is in the recording's language, for a final text built on
    /// it: the one `chosen` in the settings, or, detecting, one a check was sure of.
    public bool LanguageHolds(string? chosen)
    {
        lock (segments) return confirmed && (chosen is null || chosen == spoken);
    }

    /// The language of the light engine's text.
    public string? Language
    {
        get { lock (segments) return spoken; }
    }

    public Exception? Failed { get; private set; }

    /// What failed was getting the model.
    public bool DownloadFailed { get; private set; }

    public bool Stopped => stop.IsCancellationRequested || Running.IsCompleted;

    /// Segments transcribed so far, and the sample up to which they cover the recording.
    public (IReadOnlyList<TranscriptSegment> Segments, long DoneUntil) Result
    {
        get
        {
            lock (segments)
                return cutAt is { } at
                    ? (segments.Where(s => s.Start < Offset + at).ToList(), Math.Min(doneUntil, (long)(at * AudioFile.SpeechRate)))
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
        bool Confirmed = false, int Checks = 0);

    public Progress Snapshot
    {
        get { lock (segments) return new Progress(segments.ToList(), doneUntil, peak, light, spoken, confirmed, checks); }
    }

    readonly TimeSpan poll;
    readonly Func<string>? guess;
    readonly Fetch? fetch;

    /// captureDirectory: where the tracks grow (a continued part's folder); offset: where they
    /// start in the recording, so the segments carry the recording's times. DoneUntil stays in
    /// the tracks' own samples. resumeFrom: an earlier run's progress on the same recording
    /// (turned off, then on again), so nothing is transcribed twice. guess: the language the light
    /// engine starts in while detecting. fetch: gets its model when missing.
    public LiveTranscription(string recordingDirectory, string captureDirectory, double offset,
        Func<CancellationToken, Task<WorkerSupervisor.Lease>> worker, string? language, Device device, Progress? resumeFrom = null,
        string? whisperModel = null, TimeSpan? poll = null,
        TranscriptionEngine engine = TranscriptionEngine.Whisper, Func<string>? guess = null, Fetch? fetch = null)
    {
        this.poll = poll ?? Poll;
        this.guess = guess;
        this.fetch = fetch;
        RecordingDirectory = recordingDirectory;
        CaptureDirectory = captureDirectory;
        Offset = offset;
        if (resumeFrom is not null)
        {
            segments.AddRange(resumeFrom.Segments);
            doneUntil = resumeFrom.DoneUntil;
            peak = resumeFrom.Peak;
            light = resumeFrom.Light;
            spoken = resumeFrom.Language;
            confirmed = resumeFrom.Confirmed;
            checks = resumeFrom.Checks;
        }
        if (language is not null)
        {
            // a draft in another language than the one now chosen is redone in this one
            if (light && spoken != language)
            {
                segments.Clear();
                doneUntil = 0;
                startsOver = true;
            }
            (spoken, confirmed) = (language, true);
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
        DownloadFailed = false;
        using var lease = await worker(stop.Token);
        var api = lease.Api;
        var status = await api.GetModelsStatusAsync(device, whisperModel, engine, language, stop.Token);
        var isLight = status.Engine == TranscriptionEngine.Light;
        if (isLight) Drafting();
        if (!status.TranscriptionReady)
        {
            // Whisper's, gigabytes, waits for the job; the light engine's is small enough to get now
            if (!isLight || fetch is null) return;
            await FetchAsync(api, device, whisperModel, language);
            status = await api.GetModelsStatusAsync(device, whisperModel, engine, language, stop.Token);
            if (!status.TranscriptionReady) return;
        }
        string? asked = language;
        int? check = null;
        if (isLight)
            lock (segments)
            {
                asked = language ?? spoken ?? guess?.Invoke() ?? "en";
                spoken = asked;
                // the checks hear the recording from its start: not asked for once none is left
                if (language is null && !confirmed && checks < LightEngine.LanguageCheckSeconds.Count) check = checks;
                Publish(); // a draft started over says so before its first new line
            }
        var mics = new[] { RecordingCapture.MicFile, RecordingCapture.Mic1RawFile, RecordingCapture.Mic2RawFile }
            .Select(f => Path.Combine(CaptureDirectory, f)).Where(File.Exists).ToList();
        var system = Path.Combine(CaptureDirectory, RecordingCapture.SystemFile);
        var r = await api.LiveTranscribeAsync(new LiveRequest(mics, File.Exists(system) ? system : null, doneUntil, peak, asked, device,
            whisperModel, status.Engine, check), stop.Token);
        var added = Offset == 0 ? r.Segments : r.Segments.Select(s => s with { Start = s.Start + Offset, End = s.End + Offset }).ToList();
        lock (segments)
        {
            if (isLight && r.Language is { } heard)
            {
                if (heard != asked && doneUntil > 0)
                {
                    // with nothing shown, there is nothing to say was redone
                    startsOver |= segments.Count > 0;
                    segments.Clear();
                    doneUntil = 0;
                }
                else doneUntil = r.DoneUntil;
                spoken = heard;
                // a step that asked for no check is answered with none made: the count stays
                if (check is not null) checks = r.LanguageChecks;
                confirmed |= r.LanguageConfirmed;
            }
            else doneUntil = r.DoneUntil;
            var from = segments.Count;
            segments.AddRange(added);
            peak = r.Peak;
            light |= isLight && added.Count > 0;
            Publish(from, added);
        }
    }

    // under the lock of segments, so that updates are sent in the order of what they say
    void Publish(int from = 0, IReadOnlyList<TranscriptSegment>? added = null)
    {
        added ??= [];
        if (added.Count == 0 && !startsOver) return;
        var over = startsOver;
        startsOver = false;
        Updated?.Invoke(new LiveUpdate(RecordingDirectory, over ? 0 : from, over ? [.. segments] : added, drafting || light, over));
    }

    void Drafting()
    {
        lock (segments)
        {
            if (drafting) return;
            drafting = true;
        }
        Changed?.Invoke();
    }

    async Task FetchAsync(IWorkerApi api, Device device, string? whisperModel, string? language)
    {
        try
        {
            Report(new WorkerProgress(WorkerStage.Download, 0, 0, null));
            await fetch!(api, device, whisperModel, language, Report, stop.Token);
        }
        catch
        {
            DownloadFailed = true;
            throw;
        }
        finally
        {
            Report(null);
        }
    }

    void Report(WorkerProgress? p)
    {
        download = p;
        Changed?.Invoke();
    }

    /// At Stop: no new step starts and the one in flight stops at its next batch. A step cut
    /// short is not applied, so the result stays consistent with DoneUntil.
    public void Stop() => stop.Cancel();
}
