using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Witnix.Audio;

namespace Witnix.Platform.Windows;

/// Per-app capture (Windows 11): what the chosen processes and their children play, through
/// process loopback (NAudio's WasapiRecorder with WithProcessLoopback). The processes' streams
/// are mixed with equal weight every 10 ms, using those that delivered audio in that tick (the
/// Python app's mixer); the track is filled with silence by the clock while none plays.
///
/// A process's stream that ends by itself (a suspension can end it) is opened again; meanwhile
/// the source is stalled (KeptStreams).
///
/// Conferencing apps (Teams, Zoom) exclude their call audio from process loopback: for calls,
/// capture the whole system instead. Partial activation is fine; all processes failing throws.
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
public sealed class ProcessLoopbackSource(IReadOnlyList<int> processIds, string name) : ICaptureSource
{
    // the format process loopback is asked for (the engine converts); downmixed here
    const int Rate = 48000, Channels = 2;

    KeptStreams<WasapiRecorder>? streams;
    Timer? check;
    readonly Dictionary<int, List<float>> pending = [];
    readonly Lock gate = new();
    TimeSpan startedAt;
    Timer? mixer;
    long delivered;

    public string Name => name;
    public int SampleRate => Rate;
    public event Action<float[]>? Samples;
    public bool Stalled => streams?.Stalled ?? false;

    /// The processes whose capture could not start, with why.
    public Dictionary<int, string> Failures { get; } = [];

    public void Start()
    {
        streams = new KeptStreams<WasapiRecorder>(() => AwakeClock.Now, Open);
        startedAt = AwakeClock.Now;
        var started = 0;
        foreach (var pid in processIds)
        {
            try
            {
                lock (gate) pending[pid] = [];
                streams.Add(pid);
                started++;
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
            {
                Failures[pid] = e.Message;
            }
        }
        if (started == 0)
            throw new InvalidOperationException($"No process of {name} could be captured: {string.Join("; ", Failures.Values.Distinct())}");
        mixer = new Timer(_ => Mix(final: false), null, 10, 10);
        check = new Timer(_ => streams.Check(), null, 500, 500); // not on the mixer's: opening takes a while
    }

    WasapiRecorder Open(int pid, Action ended)
    {
        var recorder = new WasapiRecorderBuilder()
            .WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree)
            .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(Rate, Channels))
            .WithMmcssThreadPriority("Pro Audio")
            .BuildAsync().GetAwaiter().GetResult();
        try
        {
            recorder.DataAvailable += (buffer, flags, _, _) => OnData(pid, buffer, flags);
            recorder.RecordingStopped += (_, _) => ended();
            recorder.StartRecording();
        }
        catch
        {
            recorder.Dispose();
            throw;
        }
        return recorder;
    }

    void OnData(int pid, ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags)
    {
        var frames = buffer.Length / (sizeof(float) * Channels);
        var mono = new float[frames];
        if ((flags & AudioClientBufferFlags.Silent) == 0)
        {
            var samples = MemoryMarshal.Cast<byte, float>(buffer);
            for (var i = 0; i < frames; i++) mono[i] = (samples[2 * i] + samples[2 * i + 1]) / 2;
        }
        lock (gate) pending[pid].AddRange(mono);
    }

    void Mix(bool final)
    {
        lock (gate)
        {
            var ready = pending.Values.Where(b => b.Count > 0).ToList();
            if (ready.Count > 0)
            {
                var n = ready.Min(b => b.Count);
                var mixed = new float[n];
                foreach (var b in ready)
                {
                    for (var i = 0; i < n; i++) mixed[i] += b[i] / ready.Count;
                    b.RemoveRange(0, n);
                }
                Emit(mixed);
            }
            // silence by the clock while nothing plays (200 ms of slack for late packets)
            var expected = (long)(((AwakeClock.Now - startedAt).TotalSeconds - (final ? 0 : 0.2)) * Rate);
            Silence.Emit(expected - delivered, Rate, Emit);
        }
    }

    void Emit(float[] samples)
    {
        delivered += samples.Length;
        Samples?.Invoke(samples);
    }

    public void Stop()
    {
        check?.Dispose();
        check = null;
        mixer?.Dispose();
        mixer = null;
        streams?.Stop(r =>
        {
            try { r.StopRecording(); } catch (COMException) { }
        });
        Mix(final: true);
    }

    public void Dispose()
    {
        check?.Dispose();
        mixer?.Dispose();
        streams?.Dispose();
    }
}
