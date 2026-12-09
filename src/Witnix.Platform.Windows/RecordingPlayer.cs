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
        readonly TimeStretch stretch = new(reader.Rate) { Speed = speed };
        readonly float[] input = new float[2048];
        readonly double start = (double)reader.Position / reader.Rate;
        float[] output = new float[8192];
        int held, offset;   // produced samples not handed out yet
        double played;      // seconds of the recording handed out
        volatile float speedNow = (float)speed;
        bool ended;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(reader.Rate, 1);

        public double Position => start + played;
        public bool Finished { get; private set; }

        public void SetSpeed(double value) => speedNow = (float)value;

        public int Read(Span<byte> buffer)
        {
            var want = buffer.Length / sizeof(float);
            var dest = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer[..(want * sizeof(float))]);
            var written = 0;
            while (written < want)
            {
                if (held == 0 && !Refill()) break;
                var n = Math.Min(held, want - written);
                output.AsSpan(offset, n).CopyTo(dest[written..]);
                offset += n;
                held -= n;
                written += n;
                played += n * (double)speedNow / reader.Rate;
            }
            if (written == 0) Finished = true;
            return written * sizeof(float);
        }

        bool Refill()
        {
            stretch.Speed = speedNow;
            offset = 0;
            if (output.Length < input.Length * 4) output = new float[input.Length * 4];
            while (true)
            {
                if (ended)
                {
                    held = stretch.Flush(output);
                    return held > 0;
                }
                var n = reader.Read(input);
                if (n == 0)
                {
                    ended = true;
                    continue;
                }
                held = stretch.Process(input.AsSpan(0, n), output);
                if (held > 0) return true;
            }
        }
    }
}
