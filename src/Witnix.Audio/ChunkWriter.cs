using System.Buffers.Binary;
using System.Threading.Channels;

namespace Witnix.Audio;

/// Streams one track to a 16-bit mono WAV on a background thread. The capture callback only
/// enqueues (it must never touch the disk; the old in-RAM buffering ran out of memory on long
/// recordings). The header is rewritten every few seconds, so the file stays a valid WAV while
/// it grows: live transcription reads it, and a crash leaves a playable file.
public sealed class ChunkWriter : IAsyncDisposable
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);
    const int HeaderSize = 44;

    readonly Channel<float[]> queue = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true });
    readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task writing;
    readonly FileStream file;
    int prepadFrames;
    long frames;

    public string Path { get; }
    public int SampleRate { get; }
    public long FramesWritten => Interlocked.Read(ref frames);

    /// held: queued audio waits for Release (so leading silence can be decided first).
    public ChunkWriter(string path, int sampleRate, bool held = false)
    {
        Path = path;
        SampleRate = sampleRate;
        file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete);
        WriteHeader(0);
        if (!held) released.SetResult();
        writing = Task.Run(WriteLoopAsync);
    }

    /// Non-blocking; safe from the audio callback thread.
    public void Put(float[] samples)
    {
        if (samples.Length > 0) queue.Writer.TryWrite(samples);
    }

    /// Starts writing, after `leadingSilenceFrames` of silence: a track that started later than
    /// the others is padded at the start so all tracks share one timeline.
    public void Release(int leadingSilenceFrames = 0)
    {
        prepadFrames = Math.Max(0, leadingSilenceFrames);
        released.TrySetResult();
    }

    async Task WriteLoopAsync()
    {
        await released.Task;
        if (prepadFrames > 0) WritePcm(new float[prepadFrames]);
        var lastHeader = DateTime.UtcNow;
        while (await queue.Reader.WaitToReadAsync())
        {
            while (queue.Reader.TryRead(out var chunk)) WritePcm(chunk);
            if (DateTime.UtcNow - lastHeader >= FlushInterval)
            {
                UpdateHeader();
                lastHeader = DateTime.UtcNow;
            }
        }
        UpdateHeader();
    }

    void WritePcm(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var v = Math.Clamp(samples[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Round(v * 32767f));
        }
        file.Write(bytes);
        Interlocked.Add(ref frames, samples.Length);
    }

    void UpdateHeader()
    {
        var pos = file.Position;
        WriteHeader(FramesWritten);
        file.Position = pos;
        file.Flush(flushToDisk: true);
    }

    void WriteHeader(long frameCount)
    {
        var data = frameCount * 2;
        Span<byte> h = stackalloc byte[HeaderSize];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)Math.Min(uint.MaxValue, 36 + data));
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(h[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(h[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(h[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(h[34..], 16);
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)Math.Min(uint.MaxValue, data));
        file.Position = 0;
        file.Write(h);
    }

    /// Writes what is queued, finalizes the header and closes. A track that received nothing
    /// is deleted, so "no data" never shows up as an empty file.
    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        released.TrySetResult();
        await writing;
        await file.DisposeAsync();
        if (FramesWritten == 0 && prepadFrames == 0) File.Delete(Path);
    }

    /// Cuts a finished track (one this class wrote) down to `keep` frames; shorter ones stay.
    public static void Truncate(string path, long keep)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        var data = Math.Max(0, keep) * 2;
        if (f.Length <= HeaderSize + data) return;
        f.SetLength(HeaderSize + data);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, 36 + data));
        f.Position = 4;
        f.Write(size);
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, data));
        f.Position = 40;
        f.Write(size);
    }

    /// Stops without keeping the file (used when a recording fails to start).
    public async Task AbortAsync()
    {
        await DisposeAsync();
        if (File.Exists(Path)) File.Delete(Path);
    }
}
