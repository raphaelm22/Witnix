namespace Witnix.Inference.Transcription;

/// One Whisper backend: OpenVINO GenAI (Intel GPU, CPU) or whisper.cpp (NVIDIA CUDA).
/// Generate blocks and cannot be interrupted: a batch is the unit of progress and cancellation.
public interface IWhisperEngine : IDisposable
{
    /// "NVIDIA", "GPU" (Intel) or "CPU".
    string Device { get; }

    /// Transcribes 16 kHz mono speech. language like "pt" (null lets Whisper detect it).
    /// Times are relative to the start of `speech`.
    List<WhisperChunk> Generate(float[] speech, string? language);
}

/// Language: the one the text was heard in, when the engine says it (OpenVINO's does not).
public readonly record struct WhisperChunk(double Start, double End, string Text, string? Language = null);

/// A GPU backend that failed to load or to run; the caller goes on on the CPU.
public sealed class GpuBackendException(string message, Exception? inner = null) : Exception(message, inner);
