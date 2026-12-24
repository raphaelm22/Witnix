using System.Buffers.Binary;
using System.Threading.Channels;

namespace Witnix.Audio;

/// Streams one track to a 16-bit mono WAV on a background thread. The capture callback only
/// enqueues (it must never touch the disk; the old in-RAM buffering ran out of memory on long
/// recordings). The header is rewritten every few seconds, so the file stays a valid WAV while
/// it grows: live transcription reads it, and a crash leaves a playable file.
///
/// keepTrying (a recording's track): a write that fails (disk full, drive gone, file held) is
/// tried again while the audio waits, up to MaxBacklog; past that the track is lost, what comes
/// after is dropped and the file stays valid up to there. Closing goes on trying for a while,
/// as the file may be free a moment later. After a few failures in a row the file is opened
/// again: the handle of a drive that dropped stays bad when it comes back. Without it a failure ends the writer, and
/// DisposeAsync throws it.
public sealed class ChunkWriter : IAsyncDisposable
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultCloseLimit = TimeSpan.FromSeconds(10);
    static readonly TimeSpan CloseRetryDelay = TimeSpan.FromMilliseconds(200);
    const int HeaderSize = 44;
    const int ReopenAfter = 3; // failures in a row
    const FileShare Share = FileShare.Read | FileShare.Delete;

    readonly Channel<float[]> queue = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true });
    readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task writing;
    FileStream? file; // null after it was closed to be opened again
    int failures; // in a row
    int prepadFrames;
    long frames, offered, backlog; // on disk; given to Put; queued and not yet on disk
    readonly bool keepTrying;
    readonly TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool failing, lost;
    CancellationToken giveUp; // set before `closing`: when it fires, a closing writer stops trying

    public string Path { get; }
    public int SampleRate { get; }
    public long FramesWritten => Interlocked.Read(ref frames);

    /// The length the track would have had with nothing lost.
    public long FramesCaptured => Interlocked.Read(ref offered) + prepadFrames;

    /// The last write failed and is being tried again: nothing is lost so far.
    public bool Failing => failing && !lost;

    /// Audio was dropped: the file ends before the recording did.
    public bool Lost => lost;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// How much audio waits for a failing disk (5 min at 16 kHz is 19 MB).
    public TimeSpan MaxBacklog { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan CloseLimit { get; init; } = DefaultCloseLimit;

    /// held: queued audio waits for Release (so leading silence can be decided first).
    public ChunkWriter(string path, int sampleRate, bool held = false, bool keepTrying = false)
    {
        this.keepTrying = keepTrying;
        Path = path;
        SampleRate = sampleRate;
        file = new FileStream(path, FileMode.Create, FileAccess.Write, Share, bufferSize: 0);
        WriteHeader(0);
        if (!held) released.SetResult();
        writing = Task.Run(WriteLoopAsync);
    }

    /// Non-blocking; safe from the audio callback thread.
    public void Put(float[] samples)
    {
        if (samples.Length == 0) return;
        Interlocked.Add(ref offered, samples.Length);
        if (lost) return;
        // only counted against the limit while the disk fails: a mix puts hours at once
        if (Interlocked.Add(ref backlog, samples.Length) > MaxBacklog.TotalSeconds * SampleRate && failing) lost = true;
        else queue.Writer.TryWrite(samples);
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
        if (prepadFrames > 0) await PersistAudioAsync(() => WritePcm(new float[prepadFrames]));
        var lastHeader = DateTime.UtcNow;
        while (await queue.Reader.WaitToReadAsync())
        {
            while (queue.Reader.TryRead(out var chunk))
                if (await PersistAudioAsync(() => WritePcm(chunk))) Interlocked.Add(ref backlog, -chunk.Length);
            if (DateTime.UtcNow - lastHeader >= FlushInterval)
            {
                await PersistAsync(UpdateHeader);
                lastHeader = DateTime.UtcNow;
            }
        }
        await PersistAsync(UpdateHeader);
        if (lost) Seal();
    }

    // only audio that could not be written is lost; a header can be completed from the file
    async Task<bool> PersistAudioAsync(Action write)
    {
        if (await PersistAsync(write)) return true;
        lost = true;
        return false;
    }

    /// Does the write, trying again until it works. False when it was given up: the track is
    /// lost, or it is closing and the time to try ran out.
    async Task<bool> PersistAsync(Action write)
    {
        while (!lost)
        {
            var last = closing.Task.IsCompleted && giveUp.IsCancellationRequested;
            try
            {
                write();
                if (failing) CaptureLog.Write?.Invoke($"{Name}: writing again");
                failing = false;
                failures = 0;
                return true;
            }
            catch (Exception e) when (keepTrying && e is IOException or UnauthorizedAccessException)
            {
                if (!failing)
                {
                    failing = true;
                    CaptureLog.Write?.Invoke($"{Name}: writing failed, trying again: {e.Message}");
                    TryFinishHeader(); // what is on disk stays readable meanwhile
                }
                if (last) return false;
                if (++failures % ReopenAfter == 0) Close();
                if (!closing.Task.IsCompleted) await Task.WhenAny(closing.Task, Task.Delay(RetryDelay));
                else
                    await ((Task)Task.Delay(RetryDelay < CloseRetryDelay ? RetryDelay : CloseRetryDelay, giveUp))
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        return false;
    }

    string Name => System.IO.Path.GetFileName(Path);

    // the file is left as long as its header says, without the block written by halves
    void Seal()
    {
        CaptureLog.Write?.Invoke($"{Name}: audio lost, the file stops at {(double)FramesWritten / SampleRate:0} s");
        try { Opened().SetLength(HeaderSize + FramesWritten * 2); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        TryFinishHeader();
    }

    /// The file, opened again if it was closed. Never created or cut: one that is gone, or holds
    /// less than was written, is not the track any more.
    FileStream Opened()
    {
        if (file is not null) return file;
        var opened = new FileStream(Path, FileMode.Open, FileAccess.Write, Share, bufferSize: 0);
        if (opened.Length < HeaderSize + FramesWritten * 2)
        {
            opened.Dispose();
            throw new IOException($"{Name} is shorter than what was written to it");
        }
        return file = opened;
    }

    void Close()
    {
        var closed = file;
        file = null;
        try { closed?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a dead handle
    }

    void TryFinishHeader()
    {
        try { UpdateHeader(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void WritePcm(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var v = Math.Clamp(samples[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Round(v * 32767f));
        }
        // from where the audio ends, so a block written by halves does not shift what follows
        var f = Opened();
        f.Position = HeaderSize + FramesWritten * 2;
        f.Write(bytes);
        Interlocked.Add(ref frames, samples.Length);
    }

    void UpdateHeader()
    {
        WriteHeader(FramesWritten);
        Opened().Flush(flushToDisk: true);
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
        var f = Opened();
        f.Position = 0;
        f.Write(h);
    }

    public ValueTask DisposeAsync() => CloseAsync(default);

    /// Writes what is queued, finalizes the header and closes. A track that received nothing
    /// is deleted, so "no data" never shows up as an empty file. A write that is failing is
    /// tried until `giveUp` fires (without one, for CloseLimit).
    public async ValueTask CloseAsync(CancellationToken giveUp)
    {
        using var limit = giveUp.CanBeCanceled ? null : new CancellationTokenSource(CloseLimit);
        this.giveUp = limit?.Token ?? giveUp;
        queue.Writer.TryComplete();
        closing.TrySetResult();
        released.TrySetResult();
        try
        {
            await writing;
        }
        finally
        {
            Close();
        }
        if (FramesWritten == 0 && (prepadFrames == 0 || lost)) File.Delete(Path);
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
