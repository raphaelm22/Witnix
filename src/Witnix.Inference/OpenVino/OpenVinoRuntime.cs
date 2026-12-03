using System.Reflection;
using System.Runtime.InteropServices;

namespace Witnix.Inference.OpenVino;

/// Loads the OpenVINO GenAI runtime from the openvino\ folder next to the app. One OpenVINO
/// version serves both Whisper (GenAI C API) and the speaker embedder (OpenVINO C API): two
/// copies of openvino.dll in one process would clash.
public static class OpenVinoRuntime
{
    internal const string CLib = "openvino_c";
    internal const string GenAiLib = "openvino_genai_c";

    static readonly Lock Gate = new();
    static string? loadedFrom;

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, "openvino");

    public static bool IsAvailable(string? directory = null) =>
        File.Exists(Path.Combine(directory ?? DefaultDirectory, "openvino_c.dll"));

    /// Idempotent. Throws DllNotFoundException when the runtime is missing.
    public static void EnsureLoaded(string? directory = null)
    {
        directory ??= DefaultDirectory;
        lock (Gate)
        {
            if (loadedFrom is not null) return;
            if (!IsAvailable(directory)) throw new DllNotFoundException($"OpenVINO runtime not found in {directory}");
            // TBB first, so openvino.dll resolves it from this folder rather than the search path
            foreach (var dll in new[] { "tbb12.dll", "tbbmalloc.dll", "tbbbind_2_5.dll" })
            {
                var path = Path.Combine(directory, dll);
                if (File.Exists(path)) NativeLibrary.Load(path);
            }
            var dir = directory;
            NativeLibrary.SetDllImportResolver(typeof(OpenVinoRuntime).Assembly, (name, _, _) => name switch
            {
                CLib => NativeLibrary.Load(Path.Combine(dir, "openvino_c.dll")),
                GenAiLib => NativeLibrary.Load(Path.Combine(dir, "openvino_genai_c.dll")),
                _ => IntPtr.Zero,
            });
            loadedFrom = directory;
        }
    }

    internal static void Check(int status, string what)
    {
        if (status != 0) throw new OpenVinoException(what, status);
    }
}

public sealed class OpenVinoException(string call, int status)
    : Exception($"OpenVINO {call} failed with status {status}")
{
    public int Status { get; } = status;
}
