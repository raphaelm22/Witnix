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
using Witnix.Inference.Tiny;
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
    // on a gate of its own: it runs on the CPU and never waits for the GPU
    WhisperTranscriber? light;
    Diarizer? diarizer;
    SentenceEmbedder? embedder;

    /// Search embeddings run on the CPU, beside anything else.
    public Task<EmbedResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct) => Task.Run(() =>
    {
        lock (loading) embedder ??= new SentenceEmbedder(models.MiniLmModelPath, models.MiniLmVocabPath);
        return new EmbedResult(SentenceEmbedder.ModelId, embedder.Embed(texts));
    }, ct);

    SileroVad Vad()
    {
        lock (loading) return vad ??= new SileroVad(models.VadPath);
    }

    /// The light engine behind the same VAD batches as Whisper.
    WhisperTranscriber Light()
    {
        var shared = Vad();
        lock (loading)
            return light ??= new WhisperTranscriber(_ => new TinyAsr(models.TinyDir, models.TinyVadPath, models.LightLibrary), shared, new PriorityGate());
    }

    WhisperTranscriber Whisper(WhisperModel model)
    {
        var shared = Vad();
        lock (loading)
        {
            if (!whispers.TryGetValue(model.Id, out var w))
                whispers[model.Id] = w = new WhisperTranscriber(device => OpenWhisper(model, device), shared, gpu);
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

    /// The engine that transcribes here, never Auto, and why it is not the light one when that was
    /// due and cannot be used. A Mac has no light engine: all its GPUs run Whisper.
    internal static (TranscriptionEngine Engine, string? LightUnavailable) ResolveEngine(TranscriptionEngine choice, Device device,
        string? language, string libraryDir)
    {
        if (OperatingSystem.IsMacOS()) return (TranscriptionEngine.Whisper, null);
        var engine = LightEngine.Resolve(choice, choice == TranscriptionEngine.Auto && HasGpu(device), language);
        return engine == TranscriptionEngine.Light && TinyAsr.Unavailable(libraryDir) is { } why
            ? (TranscriptionEngine.Whisper, why)
            : (engine, null);
    }

    /// Whether Whisper has a GPU to run on here with the device asked for.
    static bool HasGpu(Device device) => new Gpus(NvidiaGpu.Available ? "NVIDIA" : null, HasIntelGpu() ? "GPU" : null).For(device switch
    {
        Device.Cpu => ComputeDevice.Cpu,
        Device.Gpu => ComputeDevice.Gpu,
        Device.Nvidia => ComputeDevice.Nvidia,
        _ => ComputeDevice.Auto,
    }) is not null;

    static bool HasIntelGpu()
    {
        try
        {
            return OvDevices.IntelGpus().Count > 0;
        }
        catch (Exception e) when (e is DllNotFoundException or OpenVinoException)
        {
            return false;
        }
    }

    static bool IsLightFailure(Exception e) => e is TinyAsrException or DllNotFoundException or BadImageFormatException
        or EntryPointNotFoundException or IOException or UnauthorizedAccessException;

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
            return await Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                var model = WhisperModels.Get(r.WhisperModel);
                var audio = AudioFile.ReadMono16k(r.AudioPath);
                var offset = Math.Clamp((int)(r.OffsetSeconds * AudioFile.SpeechRate), 0, audio.Length);
                var duration = audio.Length / (double)AudioFile.SpeechRate;
                var (engine, lightFailed) = ResolveEngine(r.Engine, r.Device, r.Language, models.LightLibrary);
                return await LightThenWhisperAsync(engine, lightFailed,
                    () => TranscribeLight(audio, offset, r.Language, progress, ct) is { } done
                        ? new TranscriptionResult(done.Segments, duration, "CPU", sw.Elapsed.TotalSeconds,
                            TranscriptionEngine.Light, done.Language)
                        : null,
                    async (switched, failed) =>
                    {
                        // the Host downloaded for the engine that was due, not for this one
                        if (switched) await models.EnsureWhisperAsync(ResolveDevice(r.Device), model, progress, ct);
                        var w = Whisper(model);
                        progress(new WorkerProgress(WorkerStage.Load, 0, 1, "whisper"));
                        LoadWhisper(w, model, r.Device, progress, ct);
                        progress(new WorkerProgress(WorkerStage.Load, 1, 1, w.Device));
                        var language = LanguageFor(model, r.Language);
                        var segments = w.Transcribe(audio, offset, language, Report(progress),
                            e => progress(Fallback("whisper", e)), ct);
                        return new TranscriptionResult(Texts(segments), duration, w.Device ?? "?", sw.Elapsed.TotalSeconds,
                            TranscriptionEngine.Whisper, language, failed);
                    },
                    models.Log);
            }, ct);
        }
        finally
        {
            jobs.Release();
        }
    }

    /// The light engine when it is the one due, Whisper when it is not, cannot be used (and why
    /// goes with the text) or cannot tell the language. `light` answers null for that last one;
    /// `whisper` is told whether it is standing in for the light engine.
    internal static async Task<TranscriptionResult> LightThenWhisperAsync(TranscriptionEngine due, string? lightFailed,
        Func<TranscriptionResult?> light, Func<bool, string?, Task<TranscriptionResult>> whisper, Action<string> log)
    {
        if (due == TranscriptionEngine.Light)
        {
            try
            {
                if (light() is { } done) return done;
                log("light engine: the language could not be told with confidence, transcribing with Whisper");
            }
            catch (Exception e) when (IsLightFailure(e))
            {
                lightFailed = e.Message;
            }
        }
        if (lightFailed is not null) log("light engine: " + lightFailed + "; transcribing with Whisper");
        return await whisper(due == TranscriptionEngine.Light || lightFailed is not null, lightFailed);
    }

    static Action<WhisperTranscriber.Progress> Report(Action<WorkerProgress> progress) =>
        p => progress(new WorkerProgress(WorkerStage.Transcribe, p.BatchesDone, p.Batches, p.Device, Texts(p.Segments), p.Until));

    /// Null when the recording's language cannot be told: Whisper takes it then. A recording
    /// without speech has no language to tell, and no text.
    (List<TranscriptSegment> Segments, string? Language)? TranscribeLight(float[] audio, int offset, string? language,
        Action<WorkerProgress> progress, CancellationToken ct)
    {
        var w = Light();
        progress(new WorkerProgress(WorkerStage.Load, 0, 1, "light"));
        w.Load("CPU");
        progress(new WorkerProgress(WorkerStage.Load, 1, 1, w.Device));
        if (language is null)
        {
            // one language per recording, told from all of it, not from the part asked for
            var regions = w.Vad.SpeechRegions(audio, WhisperTranscriber.MaxBatchSeconds);
            if (regions.Count == 0) return ([], null);
            language = DetectLanguage(audio, regions);
            if (language is null) return null;
        }
        return (Texts(w.Transcribe(audio, offset, language, Report(progress), ct: ct)), language);
    }

    string? DetectLanguage(float[] audio, List<(int Start, int End)> regions)
    {
        using var lid = new TinyLid(models.LidPath, models.TinyVadPath, models.LightLibrary);
        return TinyLid.Pick(audio, regions, lid.Detect);
    }

    public async Task<LiveResult> LiveTranscribeAsync(LiveRequest r, Action<WorkerProgress> progress, CancellationToken ct)
    {
        await live.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                var model = WhisperModels.Get(r.WhisperModel);
                var isLight = ResolveEngine(r.Engine, r.Device, r.Language, models.LightLibrary).Engine == TranscriptionEngine.Light;
                var w = isLight ? Light() : Whisper(model);
                if (w.Device is null)
                {
                    if (isLight) w.Load("CPU");
                    else LoadWhisper(w, model, r.Device, progress, ct);
                }
                var (mix, peak, tracks) = ReadLiveMix(r);
                if (mix.Length == 0) return new LiveResult([], r.DoneUntil, r.Peak);
                var language = isLight ? r.Language : LanguageFor(model, r.Language);
                if (isLight && language is null)
                {
                    // not before there is enough for a step
                    if (mix.Length < (LiveStep.SettleSeconds + LiveStep.Light.MinBatchSeconds) * AudioFile.SpeechRate)
                        return new LiveResult([], r.DoneUntil, r.Peak);
                    TinyLid? lid = null; // loaded only if there is speech to hear
                    (string? Language, bool Unsure, int Silence) told;
                    try
                    {
                        told = TellLive(mix, w.Vad.SpeechRegions(mix, WhisperTranscriber.MaxBatchSeconds),
                            speech => (lid ??= new TinyLid(models.LidPath, models.TinyVadPath, models.LightLibrary)).Detect(speech));
                    }
                    finally
                    {
                        lid?.Dispose();
                    }
                    if (told.Language is null) return new LiveResult([], r.DoneUntil + told.Silence, r.Peak, LanguageUnsure: told.Unsure);
                    language = told.Language;
                }
                var step = LiveStep.Run(w, mix, r.DoneUntil, peak, normalize: tracks > 1, language, isLight ? LiveStep.Light : LiveStep.Whisper, e => progress(Fallback("whisper", e)), ct);
                return new LiveResult(Texts(step.Segments), step.DoneUntil, peak, isLight ? language : null);
            }, ct);
        }
        finally
        {
            live.Release();
        }
    }

    /// The language of a live recording from what has been written of it. Unsure only once every
    /// stretch Pick listens to was there to hear: the last one still short may yet settle it.
    /// Silence: the samples before the first speech, consumed as LiveStep consumes them.
    internal static (string? Language, bool Unsure, int Silence) TellLive(float[] mix, List<(int Start, int End)> regions,
        Func<float[], (string? Language, float Probability)> detect)
    {
        var limit = mix.Length - (int)(LiveStep.SettleSeconds * AudioFile.SpeechRate);
        var silence = Math.Max(0, Math.Min(regions.Count > 0 ? regions[0].Start : limit, limit));
        if (TinyLid.Pick(mix, regions, detect) is { } language) return (language, false, silence);
        var stretches = WhisperTranscriber.PlanBatches(regions, WhisperTranscriber.MaxBatchSeconds * AudioFile.SpeechRate);
        var heard = stretches.Count > TinyLid.Stretches || (stretches.Count == TinyLid.Stretches
            && stretches[^1].Sum(r => r.End - r.Start) >= LiveStep.Whisper.MinBatchSeconds * AudioFile.SpeechRate);
        return (null, heard, silence);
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
        light?.Dispose();
        diarizer?.Dispose();
        embedder?.Dispose();
        vad?.Dispose();
    }
}
