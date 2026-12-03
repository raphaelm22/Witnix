using System.Buffers.Binary;

namespace Witnix.Audio;

/// Puts the parts of a continued recording back to back in one track file. The tracks are the
/// 16-bit mono 16 kHz WAVs the capture writes; a track a part lacks (no system audio in it,
/// say) becomes silence of that part's length, so every track keeps the same timeline.
/// Streamed: an hour-long track is never read whole.
public static class WavJoiner
{
    const int HeaderSize = 44;

    /// Each piece is a file (or null: silence) and its length in frames: a file is cut or padded
    /// to it. Written to dest.tmp first, then moved over dest (dest may be one of the pieces).
    public static void Join(IReadOnlyList<(string? Path, long Frames)> pieces, string dest)
    {
        var tmp = dest + ".tmp";
        var total = pieces.Sum(p => p.Frames);
        using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            output.Write(Header(total));
            var buffer = new byte[1 << 16];
            foreach (var (path, frames) in pieces)
            {
                var left = frames * 2;
                if (path is not null && File.Exists(path))
                {
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    input.Position = DataOffset(input);
                    while (left > 0)
                    {
                        var n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                        if (n == 0) break;
                        output.Write(buffer, 0, n);
                        left -= n;
                    }
                }
                Array.Clear(buffer);
                while (left > 0)
                {
                    var n = (int)Math.Min(buffer.Length, left);
                    output.Write(buffer, 0, n);
                    left -= n;
                }
            }
        }
        File.Move(tmp, dest, overwrite: true);
    }

    /// Frames in a 16-bit mono WAV (0 for none).
    public static long Frames(string? path)
    {
        if (path is null || !File.Exists(path)) return 0;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return (fs.Length - DataOffset(fs)) / 2;
    }

    static long DataOffset(FileStream fs)
    {
        var head = new byte[(int)Math.Min(fs.Length, 4096)];
        fs.ReadExactly(head);
        var (format, channels, rate, bits, offset) = AudioFile.Header(head);
        if (format != 1 || channels != 1 || bits != 16 || rate != AudioFile.SpeechRate)
            throw new InvalidDataException($"{Path.GetFileName(fs.Name)} is not a 16-bit mono 16 kHz WAV");
        return offset;
    }

    static byte[] Header(long frames)
    {
        var data = frames * 2;
        var h = new byte[HeaderSize];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), (uint)Math.Min(uint.MaxValue, 36 + data));
        "WAVEfmt "u8.CopyTo(h.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), AudioFile.SpeechRate);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), AudioFile.SpeechRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(34), 16);
        "data"u8.CopyTo(h.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), (uint)Math.Min(uint.MaxValue, data));
        return h;
    }
}
