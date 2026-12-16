using System.Runtime.InteropServices;
using Witnix.Audio;

namespace Witnix.Platform.Mac;

/// Plays a recording's audio on the default output, from any point, at 0.75x to 2x without
/// changing the voices' pitch. The file is read in pieces as it plays.
public sealed unsafe class RecordingPlayer : IDisposable
{
    AudioReader? reader;
    string? loadedPath;
    DateTime loadedWritten;
    StretchReader? source;
    GCHandle self;
    nint player;
    double speed = 1;

    /// Raised when playback reaches the end of the audio (not on Pause).
    public event Action? Ended;

    public bool IsPlaying => player != 0 && source is { Finished: false };

    /// Where playback is, in seconds of the recording.
    public double Position => source?.Position ?? 0;

    public double Speed
    {
        get => speed;
        set
        {
            speed = value;
            source?.SetSpeed(value);
        }
    }

    public void Play(string path, double fromSeconds)
    {
        Pause();
        // a continued recording's audio is replaced by the longer one, under the same name
        var written = File.GetLastWriteTimeUtc(path);
        if (loadedPath != path || loadedWritten != written)
        {
            reader?.Dispose();
            reader = new AudioReader(path);
            loadedPath = path;
            loadedWritten = written;
        }
        reader!.Position = (long)(Math.Max(0, fromSeconds) * reader.Rate);
        source = new StretchReader(reader, speed);
        self = GCHandle.Alloc((this, source));
        player = Native.PlayerOpen(reader.Rate, &Fill, &OnEnded, GCHandle.ToIntPtr(self), out var error);
        if (player != 0) return;
        self.Free();
        throw new InvalidOperationException(Native.Take(error));
    }

    [UnmanagedCallersOnly]
    static int Fill(nint context, float* samples, int frames)
    {
        try
        {
            var (_, source) = ((RecordingPlayer, StretchReader))GCHandle.FromIntPtr(context).Target!;
            return source.Read(new Span<float>(samples, frames));
        }
        catch (Exception)
        {
            return 0; // the file went away: the end
        }
    }

    [UnmanagedCallersOnly]
    static void OnEnded(nint context)
    {
        try
        {
            var (owner, source) = ((RecordingPlayer, StretchReader))GCHandle.FromIntPtr(context).Target!;
            // outside the audio queue's callback, which closing it would wait for
            if (source.Finished) ThreadPool.QueueUserWorkItem(_ => owner.Ended?.Invoke());
        }
        catch (Exception) { }
    }

    /// Stops where it is; Position keeps the place.
    public void Pause()
    {
        var p = player;
        player = 0;
        if (p == 0) return;
        Native.PlayerClose(p); // no callback runs after it
        self.Free();
    }

    /// Stops and closes the audio file, so the recording can be deleted.
    public void Release()
    {
        Pause();
        reader?.Dispose();
        reader = null;
        loadedPath = null;
        source = null;
    }

    public void Dispose() => Release();
}
