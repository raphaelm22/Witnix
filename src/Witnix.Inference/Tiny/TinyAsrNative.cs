using System.Runtime.InteropServices;

namespace Witnix.Inference.Tiny;

/// The calls into tinyasr.dll (tinyasr.h and tinylid.h). Strings are UTF-8; those returned are
/// the library's, valid until the next call on the same object.
static unsafe partial class TinyAsrNative
{
    const string Lib = "tinyasr";

    [LibraryImport(Lib)]
    internal static partial uint tinyasr_version();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr tinyasr_load_file(string asrPath, string vadPath, byte* error, nuint errorLength);
    [LibraryImport(Lib)]
    internal static partial void tinyasr_free(IntPtr models);
    [LibraryImport(Lib)]
    internal static partial void tinyasr_set_threads(IntPtr models, uint threads);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial IntPtr tinyasr_file_new(IntPtr models, string language, uint beam, byte* error, nuint errorLength);
    [LibraryImport(Lib)]
    internal static partial void tinyasr_file_push(IntPtr file, float* pcm, nuint samples);
    [LibraryImport(Lib)]
    internal static partial void tinyasr_file_finish(IntPtr file);
    [LibraryImport(Lib)]
    internal static partial IntPtr tinyasr_file_next(IntPtr file);
    [LibraryImport(Lib)]
    internal static partial void tinyasr_file_free(IntPtr file);

    [LibraryImport(Lib)]
    internal static partial IntPtr tinylid_load(byte* model, nuint length);
    [LibraryImport(Lib)]
    internal static partial void tinylid_free(IntPtr model);
    [LibraryImport(Lib)]
    internal static partial int tinylid_set_vad(IntPtr model, byte* vad, nuint length);
    [LibraryImport(Lib)]
    internal static partial void tinylid_set_threads(IntPtr model, uint threads);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int tinylid_detect(IntPtr model, float* audio, nuint samples, string candidates, byte* language, nuint languageLength, float* probability);
}
