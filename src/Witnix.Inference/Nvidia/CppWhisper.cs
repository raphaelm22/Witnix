using System.Runtime.InteropServices;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Nvidia;

/// Whisper on an NVIDIA GPU through whisper.cpp's CUDA build (Whisper.net), with the ggml
/// conversion of the same large-v3-turbo model. The native runtime is not shipped with the app:
/// it is downloaded on first use into `runtimeRoot`\runtimes\cuda\win-x64, next to NVIDIA's
/// cuBLAS, which it needs. One runtime per process: the first load fixes it.
public sealed class CppWhisper : IWhisperEngine
{
    public const string RuntimeSubdirectory = @"runtimes\cuda\win-x64";
    static readonly string[] CuBlas = ["cublasLt64_13.dll", "cublas64_13.dll"];
    static readonly Lock LoadGate = new();
    static string? loadedRoot;
    static volatile bool sawCudaBackend;

    readonly WhisperFactory factory;
    readonly Dictionary<string, WhisperProcessor> processors = [];

    public string Device => "NVIDIA";

    /// Throws GpuBackendException when the runtime does not load or whisper.cpp would not run on
    /// the GPU (it would quietly fall back to its own CPU code, slower than OpenVINO's).
    public CppWhisper(string modelPath, string runtimeRoot)
    {
        EnsureRuntime(runtimeRoot);
        try
        {
            sawCudaBackend = false;
            factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = true, UseFlashAttention = true });
            // whisper.cpp allocates its backends when the first state is made, so build one now
            processors[""] = Build(null);
        }
        catch (Exception e) when (e is not GpuBackendException)
        {
            throw new GpuBackendException($"whisper.cpp (CUDA) failed to load: {e.Message}", e);
        }
        if (!sawCudaBackend)
        {
            Dispose();
            throw new GpuBackendException("whisper.cpp found no CUDA device.");
        }
    }

    static void EnsureRuntime(string runtimeRoot)
    {
        lock (LoadGate)
        {
            if (loadedRoot is not null)
            {
                if (!string.Equals(loadedRoot, runtimeRoot, StringComparison.OrdinalIgnoreCase))
                    throw new GpuBackendException($"another whisper.cpp runtime is already loaded ({loadedRoot})");
                return;
            }
            var dir = Path.Combine(runtimeRoot, RuntimeSubdirectory);
            try
            {
                // cuBLAS first, so ggml-cuda resolves it from this folder rather than the search path
                foreach (var dll in CuBlas) NativeLibrary.Load(Path.Combine(dir, dll));
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
            {
                throw new GpuBackendException($"cuBLAS did not load from {dir}: {e.Message}", e);
            }
            LogProvider.AddLogger((level, message) =>
            {
                // "whisper_model_load:        CUDA0 total size =  1623.92 MB": the weights are on the GPU
                if (message?.Contains("CUDA0 total size", StringComparison.Ordinal) == true) sawCudaBackend = true;
            });
            // the loader looks for runtimes\<runtime>\<rid> next to LibraryPath's folder
            RuntimeOptions.LibraryPath = Path.Combine(runtimeRoot, "whisper.dll");
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cuda];
            loadedRoot = runtimeRoot;
        }
    }

    /// The files of the runtime, relative to its root: what the download must leave there.
    public static IReadOnlyList<string> RuntimeFiles { get; } =
        [.. new[] { "whisper.dll", "ggml-whisper.dll", "ggml-base-whisper.dll", "ggml-cpu-whisper.dll", "ggml-cuda-whisper.dll" }
            .Concat(CuBlas).Select(f => Path.Combine(RuntimeSubdirectory, f))];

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
            throw new GpuBackendException($"whisper.cpp (CUDA) failed: {e.Message}", e);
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
