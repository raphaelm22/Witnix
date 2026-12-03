using NLayer;

namespace Witnix.Audio;

/// Mono float frames from a recording's audio, read in pieces from any position: an hour of
/// speech is played and scanned without holding it in memory. MP3 (no seeking in NLayer) is
/// decoded whole on open.
public sealed class AudioReader : IDisposable
{
    readonly FileStream? wav;
    readonly int format, channels, bits, dataOffset;
    readonly float[]? decoded;
    byte[] bytes = [];

    public int Rate { get; }

    long position;

    /// The current frame; setting it seeks (clamped to the audio).
    public long Position
    {
        get => position;
        set => position = Math.Clamp(value, 0, Frames);
    }

    /// Frames in the file now (a WAV being written grows).
    public long Frames => decoded?.Length ?? (wav!.Length - dataOffset) / (channels * bits / 8);

    public double Duration => (double)Frames / Rate;

    public AudioReader(string path)
    {
        if (Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            (decoded, Rate) = AudioFile.ReadMono(path);
            return;
        }
        wav = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[(int)Math.Min(wav.Length, 4096)];
        wav.ReadExactly(head);
        (format, channels, Rate, bits, dataOffset) = AudioFile.Header(head);
    }

    /// Reads up to destination.Length frames from Position on; 0 at the end.
    public int Read(Span<float> destination)
    {
        var n = (int)Math.Min(destination.Length, Frames - position);
        if (n <= 0) return 0;
        if (decoded is not null)
        {
            decoded.AsSpan((int)position, n).CopyTo(destination);
        }
        else
        {
            var blockAlign = channels * bits / 8;
            if (bytes.Length < n * blockAlign) bytes = new byte[n * blockAlign];
            wav!.Position = dataOffset + position * blockAlign;
            wav.ReadExactly(bytes, 0, n * blockAlign);
            AudioFile.Decode(bytes.AsSpan(0, n * blockAlign), format, channels, bits, destination);
        }
        position += n;
        return n;
    }

    public void Dispose() => wav?.Dispose();
}
