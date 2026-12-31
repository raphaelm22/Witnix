using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Apple;

/// Whisper on a Mac through whisper.cpp (Whisper.net), on the Apple GPU with Metal or on the CPU,
/// with the same ggml models an NVIDIA GPU uses on Windows. The native runtime ships with the app.
public sealed class MetalWhisper : IWhisperEngine
{
    static readonly Lock LoadGate = new();
    static bool logging;
    static volatile bool sawMetal;

    readonly WhisperFactory factory;
    readonly Dictionary<string, WhisperProcessor> processors = [];

    public string Device { get; }

    /// device: "GPU" or "CPU". Throws GpuBackendException when the GPU was asked for and
    /// whisper.cpp would not use it.
    public MetalWhisper(string modelPath, string device)
    {
        Device = device;
        lock (LoadGate)
        {
            if (!logging)
            {
                // "whisper_model_load: MTL0 total size = 1623.92 MB": the model went to the GPU's memory
                LogProvider.AddLogger((_, message) =>
                {
                    if (message is not null && message.Contains("whisper_model_load:", StringComparison.Ordinal) && message.Contains("MTL", StringComparison.Ordinal)) sawMetal = true;
                });
                RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu]; // the macOS build, Metal included
                logging = true;
            }
            try
            {
                sawMetal = false;
                factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = device == "GPU", UseFlashAttention = device == "GPU" });
                processors[""] = Build(null);
            }
            catch (Exception e)
            {
                Dispose();
                throw new GpuBackendException($"whisper.cpp failed to load: {e.Message}", e);
            }
            if (device != "GPU" || sawMetal) return;
            Dispose();
            throw new GpuBackendException("whisper.cpp found no Metal device.");
        }
    }

    WhisperProcessor Build(string? language)
    {
        var b = factory.CreateBuilder().WithThreads(Math.Max(1, Environment.ProcessorCount / 2));
        b = string.IsNullOrEmpty(language) ? b.WithLanguageDetection() : b.WithLanguage(language);
        return b.Build();
    }

    public List<WhisperChunk> Generate(float[] speech, string? language)
    {
        var key = language ?? "";
        if (!processors.TryGetValue(key, out var p)) processors[key] = p = Build(language);
        var chunks = new List<WhisperChunk>();
        try
        {
            foreach (var s in p.ProcessAsync(speech).ToBlockingEnumerable())
                chunks.Add(new WhisperChunk(s.Start.TotalSeconds, s.End.TotalSeconds, s.Text, s.Language));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new GpuBackendException($"whisper.cpp failed: {e.Message}", e);
        }
        return chunks;
    }

    public void Dispose()
    {
        foreach (var p in processors.Values) p.Dispose();
        processors.Clear();
        factory?.Dispose();
    }
}
