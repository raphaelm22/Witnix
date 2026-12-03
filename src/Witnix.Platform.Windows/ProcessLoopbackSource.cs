using System.Diagnostics;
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
/// Conferencing apps (Teams, Zoom) exclude their call audio from process loopback: for calls,
/// capture the whole system instead. Partial activation is fine; all processes failing throws.
[System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
public sealed class ProcessLoopbackSource(IReadOnlyList<int> processIds, string name) : ICaptureSource
{
    // the format process loopback is asked for (the engine converts); downmixed here
    const int Rate = 48000, Channels = 2;

    readonly List<(int Pid, WasapiRecorder Recorder)> recorders = [];
    readonly Dictionary<int, List<float>> pending = [];
    readonly Lock gate = new();
    readonly Stopwatch clock = new();
    Timer? mixer;
    long delivered;

    public string Name => name;
    public int SampleRate => Rate;
    public event Action<float[]>? Samples;

    /// The processes whose capture could not start, with why.
    public Dictionary<int, string> Failures { get; } = [];

    public void Start()
    {
        foreach (var pid in processIds)
        {
            try
            {
                var recorder = new WasapiRecorderBuilder()
                    .WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree)
                    .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(Rate, Channels))
                    .WithMmcssThreadPriority("Pro Audio")
                    .BuildAsync().GetAwaiter().GetResult();
                lock (gate) pending[pid] = [];
                recorder.DataAvailable += (buffer, flags, _, _) => OnData(pid, buffer, flags);
                recorders.Add((pid, recorder));
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
            {
                Failures[pid] = e.Message;
            }
        }
        if (recorders.Count == 0)
            throw new InvalidOperationException($"No process of {name} could be captured: {string.Join("; ", Failures.Values.Distinct())}");
        clock.Restart();
        foreach (var (_, r) in recorders) r.StartRecording();
        mixer = new Timer(_ => Mix(final: false), null, 10, 10);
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
            var expected = (long)((clock.Elapsed.TotalSeconds - (final ? 0 : 0.2)) * Rate);
            if (expected > delivered) Emit(new float[expected - delivered]);
        }
    }

    void Emit(float[] samples)
    {
        delivered += samples.Length;
        Samples?.Invoke(samples);
    }

    public void Stop()
    {
        mixer?.Dispose();
        mixer = null;
        foreach (var (_, r) in recorders)
        {
            try { r.StopRecording(); } catch (COMException) { }
        }
        Mix(final: true);
    }

    public void Dispose()
    {
        mixer?.Dispose();
        foreach (var (_, r) in recorders) r.Dispose();
        recorders.Clear();
    }
}
