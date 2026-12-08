using System.Runtime.InteropServices;
using System.Text;
using Witnix.Inference.Transcription;
using static Witnix.Inference.OpenVino.OpenVinoRuntime;

namespace Witnix.Inference.OpenVino;

/// Whisper through OpenVINO GenAI's C API, with the model the Python app uses on the Intel GPU
/// (OpenVINO/whisper-large-v3-turbo-int8-ov). generate() blocks and cannot be interrupted: a
/// batch is the unit of progress and of cancellation.
public sealed partial class OvWhisper : IWhisperEngine
{
    IntPtr pipeline;

    public string Device { get; }

    /// False for the English-only models (".en"): they know no task or language token, and
    /// OpenVINO refuses a generation config that sets one.
    public bool Multilingual { get; }

    public OvWhisper(string modelDir, string device, string? cacheDir)
    {
        EnsureLoaded();
        Device = device;
        Multilingual = IsMultilingual(modelDir);
        var target = OvDevices.Target(device);
        if (cacheDir is not null)
        {
            Directory.CreateDirectory(cacheDir);
            Check(Create(modelDir, target, 2, out pipeline, "CACHE_DIR", cacheDir), "whisper_pipeline_create");
        }
        else Check(Create(modelDir, target, 0, out pipeline, null, null), "whisper_pipeline_create");
    }

    /// Transcribes 16 kHz mono speech. language like "pt" (null lets Whisper detect it).
    public List<WhisperChunk> Generate(float[] speech, string? language)
    {
        Check(GetConfig(pipeline, out var config), "get_generation_config");
        try
        {
            if (Multilingual) Check(SetTask(config, "transcribe"), "set_task");
            Check(SetReturnTimestamps(config, true), "set_return_timestamps");
            if (Multilingual && !string.IsNullOrEmpty(language)) Check(SetLanguage(config, $"<|{language}|>"), "set_language");
            Check(GenerateNative(pipeline, speech, (nuint)speech.Length, config, out var results), "generate");
            try
            {
                var chunks = new List<WhisperChunk>();
                Check(ChunksCount(results, out var n), "get_chunks_count");
                for (nuint i = 0; i < n; i++)
                {
                    Check(ChunkAt(results, i, out var chunk), "get_chunk_at");
                    try
                    {
                        Check(ChunkStart(chunk, out var s), "get_start_ts");
                        Check(ChunkEnd(chunk, out var e), "get_end_ts");
                        chunks.Add(new WhisperChunk(s, e, ChunkText(chunk)));
                    }
                    finally { ChunkFree(chunk); }
                }
                return chunks;
            }
            finally { ResultsFree(results); }
        }
        finally { ConfigFree(config); }
    }

    /// generation_config.json's is_multilingual; a model without the flag is multilingual, as
    /// the large models the app first shipped with are.
    static bool IsMultilingual(string modelDir)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, "generation_config.json")));
            return !doc.RootElement.TryGetProperty("is_multilingual", out var m) || m.ValueKind != System.Text.Json.JsonValueKind.False;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (pipeline != IntPtr.Zero) { PipelineFree(pipeline); pipeline = IntPtr.Zero; }
    }

    // C API string getters: once for the size (including the terminating zero), then fill
    static string ChunkText(IntPtr chunk)
    {
        nuint size = 0;
        Check(ChunkGetText(chunk, null, ref size), "chunk_get_text");
        var buf = new byte[(int)size];
        Check(ChunkGetText(chunk, buf, ref size), "chunk_get_text");
        return Encoding.UTF8.GetString(buf, 0, Math.Max(0, (int)size - 1));
    }

    // varargs on Windows x64 pass like fixed arguments: one (key, value) pair declared explicitly
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_pipeline_create", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Create(string modelsPath, string device, nuint propertyArgsSize, out IntPtr pipeline, string? key, string? value);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_pipeline_free")]
    private static partial void PipelineFree(IntPtr pipeline);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_pipeline_get_generation_config")]
    private static partial int GetConfig(IntPtr pipeline, out IntPtr config);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_generation_config_free")]
    private static partial void ConfigFree(IntPtr config);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_generation_config_set_task", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetTask(IntPtr config, string task);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_generation_config_set_language", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetLanguage(IntPtr config, string language);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_generation_config_set_return_timestamps")]
    private static partial int SetReturnTimestamps(IntPtr config, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_pipeline_generate")]
    private static partial int GenerateNative(IntPtr pipeline, float[] speech, nuint size, IntPtr config, out IntPtr results);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_results_free")]
    private static partial void ResultsFree(IntPtr results);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_results_get_chunks_count")]
    private static partial int ChunksCount(IntPtr results, out nuint count);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_results_get_chunk_at")]
    private static partial int ChunkAt(IntPtr results, nuint index, out IntPtr chunk);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_result_chunk_free")]
    private static partial void ChunkFree(IntPtr chunk);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_result_chunk_get_start_ts")]
    private static partial int ChunkStart(IntPtr chunk, out float start);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_result_chunk_get_end_ts")]
    private static partial int ChunkEnd(IntPtr chunk, out float end);
    [LibraryImport(GenAiLib, EntryPoint = "ov_genai_whisper_decoded_result_chunk_get_text")]
    private static partial int ChunkGetText(IntPtr chunk, byte[]? text, ref nuint size);
}
