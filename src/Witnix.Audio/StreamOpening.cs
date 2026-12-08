namespace Witnix.Audio;

/// Windows refused to open the stream with E_INVALIDARG in mono float and in the device's own
/// format alike. That is not about the format: security software that guards the microphone and
/// the system audio shows up this way (the code is all Windows says, so it is a likely cause, not
/// a certain one).
public sealed class AudioRefusedException(string message, Exception inner) : InvalidOperationException(message, inner);

/// One way of opening a capture stream, with the format it asks for (for the log).
public readonly record struct StreamAttempt<T>(string Format, Func<T> Open);

public static class StreamOpening
{
    const int InvalidArgument = unchecked((int)0x80070057);

    /// Mono float first, then the device's own format (null when it cannot be used). Each
    /// refusal is logged with its HRESULT.
    public static T Open<T>(string device, StreamAttempt<T> monoFloat, Func<StreamAttempt<T>?> ownFormat)
    {
        try
        {
            return monoFloat.Open();
        }
        catch (Exception first) when (first is not OutOfMemoryException)
        {
            Log(device, monoFloat.Format, first);
            if (ownFormat() is not { } second) throw;
            try
            {
                return second.Open();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log(device, second.Format, e);
                if (first.HResult == InvalidArgument && e.HResult == InvalidArgument) throw new AudioRefusedException(e.Message, e);
                throw;
            }
        }
    }

    static void Log(string device, string format, Exception e) =>
        CaptureLog.Write?.Invoke($"{device}: opening as {format} failed, 0x{e.HResult:X8}: {e.Message}");
}
