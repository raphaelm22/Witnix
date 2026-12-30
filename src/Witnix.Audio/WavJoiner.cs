using System.Buffers.Binary;

namespace Witnix.Audio;

/// Puts the parts of a continued recording back to back in one track file. The tracks are the
/// 16-bit mono 16 kHz WAVs the capture writes; a track a part lacks (no system audio in it,
/// say) becomes silence of that part's length, so every track keeps the same timeline.
/// Streamed: an hour-long track is never read whole.
public static class WavJoiner
{
    const int HeaderSize = 44;

    public static void Join(IReadOnlyList<(string? Path, long Frames)> pieces, string dest) => JoinAll([(pieces, dest)]);

    /// Joins several tracks, all or none: each is written to dest.tmp first, and only when every
    /// one is ready are they put over their dests (a dest may be one of its pieces). A failure
    /// leaves every dest as it was, so the tracks never end up with different lengths.
    /// Each piece is a file (or null: silence) and its length in frames: a file is cut or padded to it.
    public static void JoinAll(IReadOnlyList<(IReadOnlyList<(string? Path, long Frames)> Pieces, string Dest)> tracks)
    {
        var written = new List<(string Tmp, string Dest)>();
        try
        {
            foreach (var (pieces, dest) in tracks)
            {
                var tmp = dest + ".tmp";
                written.Add((tmp, dest));
                Write(pieces, tmp);
            }
        }
        catch
        {
            foreach (var (tmp, _) in written) TryDelete(tmp);
            throw;
        }
        var replaced = new List<(string Dest, string? Old)>();
        try
        {
            foreach (var (tmp, dest) in written) replaced.Add((dest, Replace(tmp, dest)));
        }
        catch
        {
            foreach (var (dest, old) in replaced)
                if (old is not null)
                    try { File.Move(old, dest, overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            foreach (var (tmp, _) in written) TryDelete(tmp);
            throw;
        }
        foreach (var (_, old) in replaced)
            if (old is not null) TryDelete(old);
    }

    static void Write(IReadOnlyList<(string? Path, long Frames)> pieces, string tmp)
    {
        var total = pieces.Sum(p => p.Frames);
        using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write);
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

    /// Puts tmp in dest's place; returns where the old dest went (null when there was none).
    /// Windows refuses to replace a file that anything has open, even one opened with
    /// FileShare.Delete (the app's player keeps the recording's audio open after playing it),
    /// but it lets such a file be renamed: the old one is moved aside, then tmp takes its name.
    /// The holder keeps reading the old file, and its deletion waits for it to close.
    static string? Replace(string tmp, string dest)
    {
        string? old = null;
        if (File.Exists(dest))
        {
            old = dest + "." + Guid.NewGuid().ToString("N")[..8] + ".old";
            Retry(() => File.Move(dest, old));
        }
        try
        {
            Retry(() => File.Move(tmp, dest));
        }
        catch
        {
            if (old is not null) File.Move(old, dest);
            throw;
        }
        return old;
    }

    // an antivirus scan or the search indexer may hold a new file for a moment
    static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(200);
            }
        }
    }

    /// Removes what an earlier join left in a recording's folder: the old tracks it moved aside
    /// (their deletion waited for a reader) and half-written ones.
    public static void DeleteLeftovers(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var pattern in new[] { "*.wav.????????.old", "*.wav.tmp" })
            foreach (var f in Directory.GetFiles(directory, pattern)) TryDelete(f);
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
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

    internal static byte[] Header(long frames, int rate = AudioFile.SpeechRate)
    {
        var data = frames * 2;
        var h = new byte[HeaderSize];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), (uint)Math.Min(uint.MaxValue, 36 + data));
        "WAVEfmt "u8.CopyTo(h.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(34), 16);
        "data"u8.CopyTo(h.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(40), (uint)Math.Min(uint.MaxValue, data));
        return h;
    }
}
