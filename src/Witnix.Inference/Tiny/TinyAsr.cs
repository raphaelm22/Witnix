using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Witnix.Inference.Transcription;
using static Witnix.Inference.Tiny.TinyAsrNative;

namespace Witnix.Inference.Tiny;

/// The light engine could not load or run; the caller goes on with Whisper.
public sealed class TinyAsrException(string message, Exception? inner = null) : Exception(message, inner);

/// The light engine: TinyASR (Apache-2.0) on the CPU, with the DLL in the tinyasr\ folder next
/// to the app (build/build-tinyasr.ps1) and the language packs in `modelsDir`. It is given the
/// same batches of speech as Whisper and uses the library's file mode on each one, never on the
/// whole recording, where it loses speech after pauses. A pack is loaded when its first language
/// is asked for. Not thread-safe: one batch at a time.
public sealed unsafe class TinyAsr : IWhisperEngine
{
    public const string LatinPack = "en-es-it-pt.tzf";
    public const string FrenchGermanPack = "fr-de.tzf";
    public const double MaxChunkSeconds = 12;
    const double PauseSeconds = 0.7;
    const uint LibraryVersion = 10;

    static readonly Lock Gate = new();
    static bool loaded;

    readonly string modelsDir, vadPath;
    readonly Dictionary<string, IntPtr> packs = [];

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "tinyasr");

    public static string PackFor(string language) => language is "fr" or "de" ? FrenchGermanPack : LatinPack;

    /// The threads either model may use: more than four bring nothing.
    internal static uint Threads => (uint)Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// Why the library cannot be used here (missing, blocked, built for another processor), or
    /// null when it can.
    public static string? Unavailable(string? directory = null)
    {
        var path = Path.Combine(directory ?? DefaultDirectory, "tinyasr.dll");
        if (!File.Exists(path)) return $"{path} is missing";
        try
        {
            lock (Gate)
            {
                if (loaded) return null;
                // loaded by its path, so that the imports by name find this one
                NativeLibrary.Load(path);
                if (tinyasr_version() is var v && v != LibraryVersion) return $"{path} is version {v}, not {LibraryVersion}";
                loaded = true;
                return null;
            }
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or FileLoadException)
        {
            return $"{path} did not load: {e.Message}";
        }
    }

    public TinyAsr(string modelsDir, string vadPath, string? libraryDir = null)
    {
        if (Unavailable(libraryDir) is { } why) throw new TinyAsrException(why);
        this.modelsDir = modelsDir;
        this.vadPath = vadPath;
    }

    public string Device => "CPU";

    IntPtr Pack(string language)
    {
        var name = PackFor(language);
        if (packs.TryGetValue(name, out var models)) return models;
        var error = stackalloc byte[512];
        models = tinyasr_load_file(Path.Combine(modelsDir, name), vadPath, error, 512);
        if (models == IntPtr.Zero) throw new TinyAsrException($"TinyASR did not load {name}: {Marshal.PtrToStringUTF8((IntPtr)error)}");
        tinyasr_set_threads(models, Threads);
        return packs[name] = models;
    }

    /// language is required: the library never guesses it (TinyLid does).
    public List<WhisperChunk> Generate(float[] speech, string? language)
    {
        ArgumentException.ThrowIfNullOrEmpty(language);
        var models = Pack(language);
        var error = stackalloc byte[512];
        // beam 0 is the library's default width
        var file = tinyasr_file_new(models, language, 0, error, 512);
        if (file == IntPtr.Zero) throw new TinyAsrException($"TinyASR refused {language}: {Marshal.PtrToStringUTF8((IntPtr)error)}");
        try
        {
            fixed (float* pcm = speech) tinyasr_file_push(file, pcm, (nuint)speech.Length);
            tinyasr_file_finish(file);
            var words = new List<Word>();
            for (var json = tinyasr_file_next(file); json != IntPtr.Zero; json = tinyasr_file_next(file))
                words.AddRange(Read(Marshal.PtrToStringUTF8(json)!));
            return Group(words);
        }
        finally
        {
            tinyasr_file_free(file);
        }
    }

    internal readonly record struct Word(string Text, double Start, double End);

    static List<Word> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(w => new Word(
            w.GetProperty("text").GetString() ?? "", w.GetProperty("start").GetDouble(), w.GetProperty("end").GetDouble())).ToList();
    }

    /// The library gives words; the transcript reads by segments, as Whisper's does: one ends
    /// with its sentence, at a pause, or before it grows past MaxChunkSeconds.
    internal static List<WhisperChunk> Group(IReadOnlyList<Word> words)
    {
        var chunks = new List<WhisperChunk>();
        var text = new StringBuilder();
        double start = 0, end = 0;
        void Close()
        {
            if (text.Length > 0) chunks.Add(new WhisperChunk(start, end, text.ToString()));
            text.Clear();
        }
        foreach (var word in words)
        {
            var t = word.Text.Trim();
            if (t.Length == 0) continue;
            if (text.Length > 0 && (word.Start - end >= PauseSeconds || word.End - start > MaxChunkSeconds)) Close();
            if (text.Length == 0) start = word.Start;
            else text.Append(' ');
            text.Append(t);
            end = word.End;
            if (t[^1] is '.' or '?' or '!' or '…') Close();
        }
        Close();
        return chunks;
    }

    public void Dispose()
    {
        foreach (var models in packs.Values) tinyasr_free(models);
        packs.Clear();
    }
}
