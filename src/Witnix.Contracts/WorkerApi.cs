namespace Witnix.Contracts;

/// What the Host asks of the Worker. The Worker runs inference only: it reads audio from disk
/// and returns results; the Host is the only writer of recording folders. Cancelling a job is
/// done by killing the Worker process, so there is no cancel call here.
[StreamJsonRpc.JsonRpcContract, PolyType.GenerateShape(IncludeMethods = PolyType.MethodShapeFlags.PublicInstance)]
public partial interface IWorkerApi
{
    /// First call on every connection: proves the caller is the Host that started this Worker
    /// (the secret it wrote to the Worker's stdin) and checks the contract version.
    Task<WorkerHello> HelloAsync(int contractVersion, string secret, CancellationToken ct = default);

    /// Which models are on disk for transcribing on `device`, and which would have to be
    /// downloaded. On an NVIDIA GPU, "whisper" is the whisper.cpp model and "nvidia" the CUDA
    /// runtime (whisper.cpp's CUDA build and NVIDIA's cuBLAS).
    Task<ModelsStatus> GetModelsStatusAsync(Device device, string? whisperModel, CancellationToken ct = default);

    /// The devices here, for the system status: OpenVINO's other than GPUs ("CPU", "NPU"), one
    /// "GPU:<name>" per Intel GPU (OpenVINO), and one "CUDA:<name>" per NVIDIA GPU that can run
    /// the CUDA runtime; on a Mac, "METAL:<name>".
    Task<IReadOnlyList<string>> GetDevicesAsync(CancellationToken ct = default);

    /// Downloads what is missing (resumable, checked against its hash). The Hugging Face token
    /// is only needed for the gated PLDA files; it is used for this call and not kept.
    Task<ModelsStatus> EnsureModelsAsync(bool diarization, string? huggingFaceToken, Device device, string? whisperModel, CancellationToken ct = default);

    Task<TranscriptionResult> TranscribeAsync(TranscribeRequest request, CancellationToken ct = default);

    Task<DiarizationResult> DiarizeAsync(DiarizeRequest request, CancellationToken ct = default);

    /// One step of transcription while recording: reads the growing track files from
    /// DoneUntil on and transcribes the speech that has settled. Its GPU batches go before a
    /// running job's. Stateless: the Host keeps DoneUntil and the running peak.
    Task<LiveResult> LiveTranscribeAsync(LiveRequest request, CancellationToken ct = default);

    /// "You" / "Remote" per segment from the microphone and system tracks, when full
    /// diarization is unavailable (no token, PLDA not downloaded).
    Task<string[]> SimpleDiarizeAsync(SimpleDiarizeRequest request, CancellationToken ct = default);

    /// Sentence embeddings for semantic search (the model is downloaded on first use), unit
    /// length; and the id of the model, which keys the per-recording cache.
    Task<EmbedResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);

    Task ShutdownAsync(CancellationToken ct = default);

    /// Progress of the current call: downloads, transcription batches, diarization windows,
    /// and device fallbacks.
    event EventHandler<WorkerProgress> Progress;
}

public sealed record WorkerHello(int ContractVersion, string AppVersion, int ProcessId);

/// Auto: an NVIDIA GPU (CUDA) when there is one, else the Intel GPU (OpenVINO), else the CPU.
/// Gpu is the Intel GPU.
public enum Device { Auto, Gpu, Cpu, Nvidia }

public sealed record ModelState(string Name, bool Present, long Bytes, bool NeedsToken);

public sealed record ModelsStatus(IReadOnlyList<ModelState> Models)
{
    public bool TranscriptionReady => Models.Where(m => m.Name is "whisper" or "vad" or "nvidia").All(m => m.Present);
    public bool DiarizationReady => Models.Where(m => m.Name is "segmentation" or "embedder" or "plda").All(m => m.Present);
}

/// OffsetSeconds lets the Host transcribe only the tail that live transcription left.
/// WhisperModel: a WhisperModels id; null for the default.
public sealed record TranscribeRequest(string AudioPath, double OffsetSeconds, string? Language, Device Device, string? WhisperModel = null);

public sealed record TranscriptSegment(double Start, double End, string Text);

public sealed record TranscriptionResult(IReadOnlyList<TranscriptSegment> Segments, double DurationSeconds, string DeviceUsed, double Seconds);

/// MaxSpeakers: the most speakers to report (the most similar ones merge beyond it).
/// OffsetSeconds: only the audio from there on (a continued part); turns keep the file's times.
public sealed record DiarizeRequest(string AudioPath, Device Device, int? MaxSpeakers = null, double OffsetSeconds = 0);

/// DoneUntil in 16 kHz samples of the recording; Peak: the live mix's running peak so far.
public sealed record LiveRequest(IReadOnlyList<string> MicPaths, string? SystemPath, long DoneUntil, float Peak, string? Language, Device Device, string? WhisperModel = null);

public sealed record LiveResult(IReadOnlyList<TranscriptSegment> Segments, long DoneUntil, float Peak);

public sealed record SpeakerTurn(double Start, double End, string Speaker);

/// Centroids are the raw speaker embeddings (256 values), what voice profiles store.
public sealed record DiarizationResult(IReadOnlyList<SpeakerTurn> Turns, IReadOnlyDictionary<string, float[]> Centroids, string DeviceUsed, double Seconds);

public sealed record SimpleDiarizeRequest(string? MicPath, string? SystemPath, IReadOnlyList<double[]> Segments);

public sealed record EmbedResult(string ModelId, IReadOnlyList<float[]> Vectors);

public enum WorkerStage { Download, Load, Transcribe, Diarize, DeviceFallback }

/// Load: Done 0 as it starts (Detail: what), 1 once loaded (Detail: the device). Transcribe and
/// Diarize: Done 0 when the steps are known, then one event per step, Detail the device.
/// Segments, with each transcribed batch: its text, in the recording's time. Until: the second of
/// the recording up to which everything is transcribed, where a second attempt goes on from.
public sealed record WorkerProgress(WorkerStage Stage, long Done, long Total, string? Detail,
    IReadOnlyList<TranscriptSegment>? Segments = null, double Until = 0);
