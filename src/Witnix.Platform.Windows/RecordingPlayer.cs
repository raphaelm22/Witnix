using NAudio.Wave;
using Witnix.Audio;

namespace Witnix.Platform.Windows;

/// Plays a recording's audio on the default output, from any point, at 0.75x to 2x without
/// changing the voices' pitch. The file is read in pieces as it plays.
public sealed class RecordingPlayer : IDisposable
{
    AudioReader? reader;
    string? loadedPath;
    DateTime loadedWritten;
    StretchProvider? provider;
    WasapiPlayer? player;
    double speed = 1;

    /// Raised when playback reaches the end of the audio (not on Pause).
    public event Action? Ended;

    public bool IsPlaying => player?.PlaybackState == PlaybackState.Playing;

    /// Where playback is, in seconds of the recording.
    public double Position => provider?.Position ?? 0;

    public double Speed
    {
        get => speed;
        set
        {
            speed = value;
            provider?.SetSpeed(value);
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
        var p = provider = new StretchProvider(reader, speed);
        var w = player = new WasapiPlayerBuilder().WithSharedMode().Build();
        w.PlaybackStopped += (_, _) =>
        {
            if (p.Finished) Ended?.Invoke();
        };
        w.Init(p);
        w.Play();
    }

    /// Stops where it is; Position keeps the place.
    public void Pause()
    {
        var w = player;
        player = null;
        if (w is null) return;
        w.Stop();
        w.Dispose();
    }

    /// Stops and closes the audio file, so the recording can be deleted.
    public void Release()
    {
        Pause();
        reader?.Dispose();
        reader = null;
        loadedPath = null;
        provider = null;
    }

    public void Dispose() => Release();

    /// The file through the time stretch, as float samples for WASAPI.
    sealed class StretchProvider(AudioReader reader, double speed) : IWaveProvider
    {
        readonly StretchReader source = new(reader, speed);

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(reader.Rate, 1);

        public double Position => source.Position;
        public bool Finished => source.Finished;
        public void SetSpeed(double value) => source.SetSpeed(value);

        public int Read(Span<byte> buffer) =>
            source.Read(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer[..(buffer.Length / sizeof(float) * sizeof(float))])) * sizeof(float);
    }
}
