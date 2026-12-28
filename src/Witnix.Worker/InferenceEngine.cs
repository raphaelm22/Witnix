using System.Diagnostics;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Inference;
using Witnix.Inference.Apple;
using Witnix.Inference.Diarization;
using Witnix.Inference.Nvidia;
using Witnix.Inference.OpenVino;
using Witnix.Inference.Search;
using Witnix.Inference.Transcription;
using Witnix.Worker.Models;

namespace Witnix.Worker;

/// The models, loaded on first use and kept resident between jobs: loading costs seconds to
/// tens of seconds (the first GPU compile ~40 s; later ones come from the cache). Job calls run
/// one at a time; a live-transcription step can run beside a job, and the GPU gate lets its
/// batches go first.
sealed class InferenceEngine(ModelStore models, string cacheDir) : IDisposable
{
    readonly SemaphoreSlim jobs = new(1, 1);
    readonly SemaphoreSlim live = new(1, 1);
    readonly Lock loading = new();
    readonly PriorityGate gpu = new();
    SileroVad? vad;
    // one per Whisper model used since the Worker started (the setting changed mid-session):
    // a job and a live step may still be on the previous one, and the Worker exits when idle
    readonly Dictionary<string, WhisperTranscriber> whispers = [];
    Diarizer? diarizer;
    SentenceEmbedder? embedder;

    /// Search embeddings run on the CPU, beside anything else.
    public Task<EmbedResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct) => Task.Run(() =>
    {
        lock (loading) embedder ??= new SentenceEmbedder(models.MiniLmModelPath, models.MiniLmVocabPath);
        return new EmbedResult(SentenceEmbedder.ModelId, embedder.Embed(texts));
    }, ct);

    WhisperTranscriber Whisper(WhisperModel model)
    {
        lock (loading)
        {
            vad ??= new SileroVad(models.VadPath);
            if (!whispers.TryGetValue(model.Id, out var w))
                whispers[model.Id] = w = new WhisperTranscriber(device => OpenWhisper(model, device), vad, gpu);
            return w;
        }
    }

    /// An NVIDIA GPU runs whisper.cpp (CUDA); the Intel GPU and the CPU run OpenVINO, which is
    /// also where an NVIDIA GPU that fails hands over to. On a Mac it is whisper.cpp for both.
    IWhisperEngine OpenWhisper(WhisperModel model, string device) => OperatingSystem.IsMacOS()
        ? new MetalWhisper(models.GgmlPath(model), device)
        : device == "NVIDIA"
        ? new CppWhisper(models.GgmlPath(model), models.NvidiaRuntimeRoot)
        : new OvWhisper(models.WhisperDir(model) ?? throw new WhisperModelMissingException(), device, cacheDir);

    /// The English-only models only transcribe English: they always get "en", so whisper.cpp
    /// does not try to detect a language on them (OvWhisper sets no language token on them).
    internal static string? LanguageFor(WhisperModel model, string? language) => model.EnglishOnly ? "en" : language;

    sealed class WhisperModelMissingException() : Exception("The Whisper model (OpenVINO) is not downloaded.");

    /// Loads Whisper on the device asked for, reporting a fallback to the CPU. An NVIDIA GPU that
    /// fails falls back to OpenVINO on the CPU, whose model is only downloaded then.
    void LoadWhisper(WhisperTranscriber w, WhisperModel model, Device requested, Action<WorkerProgress> progress, CancellationToken ct)
    {
        var device = ResolveDevice(requested);
        if (requested == Device.Nvidia && device != "NVIDIA" && !OperatingSystem.IsMacOS())
            progress(new WorkerProgress(WorkerStage.DeviceFallback, 0, 0,
                "whisper: no NVIDIA GPU usable here (it needs a driver for CUDA 13 or newer), using " + device));
        Exception? error;
        try
        {
            error = w.Load(device);
        }
        catch (WhisperModelMissingException)
        {
            models.EnsureWhisperAsync("CPU", model, progress, ct).GetAwaiter().GetResult();
            error = w.Load(device);
        }
        if (error is not null) progress(Fallback("whisper", error));
    }

    /// The engine device for a requested one: Auto prefers an NVIDIA GPU, then the Intel GPU
    /// (OpenVINO falls back to the CPU when there is none). NVIDIA asked for but not usable
    /// here goes the Auto way.
    internal static string ResolveDevice(Device d) => d switch
    {
        Device.Cpu => "CPU",
        _ when OperatingSystem.IsMacOS() => "GPU", // the Apple GPU, whatever the settings brought from Windows say
        Device.Gpu => "GPU",
        _ when NvidiaGpu.Available => "NVIDIA",
        _ => "GPU",
    };

    /// The speaker embedder follows Whisper: on an NVIDIA GPU it runs on DirectML (OpenVINO
    /// cannot use it), with the same result as OpenVINO and ~2x faster than the Intel iGPU.
    static string EmbedderDevice(Device d) => ResolveDevice(d);

    public async Task<TranscriptionResult> TranscribeAsync(TranscribeRequest r, Action<WorkerProgress> progress, CancellationToken ct)
    {
        await jobs.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var model = WhisperModels.Get(r.WhisperModel);
                var w = Whisper(model);
                progress(new WorkerProgress(WorkerStage.Load, 0, 1, "whisper"));
                LoadWhisper(w, model, r.Device, progress, ct);
                progress(new WorkerProgress(WorkerStage.Load, 1, 1, w.Device));
                var audio = AudioFile.ReadMono16k(r.AudioPath);
                var offset = Math.Clamp((int)(r.OffsetSeconds * AudioFile.SpeechRate), 0, audio.Length);
                var segments = w.Transcribe(audio, offset, LanguageFor(model, r.Language),
                    p => progress(new WorkerProgress(WorkerStage.Transcribe, p.BatchesDone, p.Batches, p.Device, Texts(p.Segments), p.Until)),
                    e => progress(Fallback("whisper", e)), ct);
                return new TranscriptionResult(Texts(segments),
                    audio.Length / (double)AudioFile.SpeechRate, w.Device ?? "?", sw.Elapsed.TotalSeconds);
            }, ct);
        }
        finally
        {
            jobs.Release();
        }
    }

    public async Task<LiveResult> LiveTranscribeAsync(LiveRequest r, Action<WorkerProgress> progress, CancellationToken ct)
    {
        await live.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                var model = WhisperModels.Get(r.WhisperModel);
                var w = Whisper(model);
                if (w.Device is null) LoadWhisper(w, model, r.Device, progress, ct);
                var (mix, peak, tracks) = ReadLiveMix(r);
                if (mix.Length == 0) return new LiveResult([], r.DoneUntil, r.Peak);
                var step = LiveStep.Run(w, mix, r.DoneUntil, peak, normalize: tracks > 1, LanguageFor(model, r.Language), e => progress(Fallback("whisper", e)), ct);
                return new LiveResult(Texts(step.Segments), step.DoneUntil, peak);
            }, ct);
        }
        finally
        {
            live.Release();
        }
    }

    static List<TranscriptSegment> Texts(IEnumerable<WhisperTranscriber.Segment> segments) =>
        segments.Select(s => new TranscriptSegment(s.Start, s.End, s.Text)).ToList();

    /// The live mix from DoneUntil on, as RecordingCapture mixes at Stop: microphones summed,
    /// then 0.5/0.5 with system audio; only as far as every track has been written.
    static (float[] Mix, float Peak, int Tracks) ReadLiveMix(LiveRequest r)
    {
        var mics = r.MicPaths.Where(File.Exists).Select(p => AudioFile.ReadWavFrom(p, r.DoneUntil)).ToList();
        float[]? system = r.SystemPath is not null && File.Exists(r.SystemPath) ? AudioFile.ReadWavFrom(r.SystemPath, r.DoneUntil).Samples : null;
        var all = mics.Select(m => m.Samples).Concat(system is null ? [] : [system]).ToList();
        if (all.Count == 0) return ([], r.Peak, 0);
        var frames = all.Min(a => a.Length);
        var mix = new float[frames];
        foreach (var m in mics)
            for (var i = 0; i < frames; i++) mix[i] += m.Samples[i];
        if (system is { } sys)
        {
            var hasMic = mics.Count > 0;
            for (var i = 0; i < frames; i++) mix[i] = hasMic ? 0.5f * mix[i] + 0.5f * sys[i] : sys[i];
        }
        var peak = r.Peak;
        foreach (var x in mix) peak = Math.Max(peak, Math.Abs(x));
        return (mix, peak, (mics.Count > 0 ? 1 : 0) + (system is null ? 0 : 1));
    }

    public async Task<DiarizationResult> DiarizeAsync(DiarizeRequest r, Action<WorkerProgress> progress, CancellationToken ct)
    {
        await jobs.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var plda = models.PldaPaths ?? throw new InvalidOperationException("The diarization model (PLDA) is not downloaded.");
                lock (loading) diarizer ??= new Diarizer(models.SegmentationPath, models.EmbedderPath, new Plda(plda.Transform, plda.Plda), cacheDir, gpu);
                progress(new WorkerProgress(WorkerStage.Load, 0, 1, "embedder"));
                if (diarizer.Load(EmbedderDevice(r.Device)) is { } loadError) progress(Fallback("embedder", loadError));
                progress(new WorkerProgress(WorkerStage.Load, 1, 1, diarizer.EmbeddingDevice));
                var audio = AudioFile.ReadMono16k(r.AudioPath);
                var skip = Math.Clamp((int)(r.OffsetSeconds * AudioFile.SpeechRate), 0, audio.Length);
                if (skip > 0) audio = audio[skip..];
                var result = diarizer.Run(audio,
                    p => progress(new WorkerProgress(WorkerStage.Diarize, p.WindowsDone, p.Windows, diarizer.EmbeddingDevice)),
                    e => progress(Fallback("embedder", e)), ct, r.MaxSpeakers);
                var shift = skip / (double)AudioFile.SpeechRate;
                return new DiarizationResult(result.Turns.Select(t => new SpeakerTurn(t.Start + shift, t.End + shift, t.Speaker)).ToList(),
                    result.Centroids, result.EmbeddingDevice, sw.Elapsed.TotalSeconds);
            }, ct);
        }
        finally
        {
            jobs.Release();
        }
    }

    public static string[] SimpleDiarize(SimpleDiarizeRequest r)
    {
        (float[] Samples, int Rate)? Read(string? p) => p is not null && File.Exists(p) ? AudioFile.ReadMono(p) : null;
        var mic = Read(r.MicPath);
        var system = Read(r.SystemPath);
        return SpeakerAssignment.YouOrRemote(r.Segments.Select(s => (s[0], s[1])).ToList(),
            mic?.Samples, mic?.Rate ?? 1, system?.Samples, system?.Rate ?? 1);
    }

    static WorkerProgress Fallback(string model, Exception e) =>
        new(WorkerStage.DeviceFallback, 0, 0, $"{model}: GPU failed ({e.Message}), using the CPU");

    public void Dispose()
    {
        foreach (var w in whispers.Values) w.Dispose();
        diarizer?.Dispose();
        embedder?.Dispose();
        vad?.Dispose();
    }
}
