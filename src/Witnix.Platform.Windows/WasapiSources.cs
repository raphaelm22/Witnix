using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Witnix.Audio;

namespace Witnix.Platform.Windows;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// Audio endpoints through WASAPI.
public static class AudioDevices
{
    public static List<AudioDevice> Microphones() => List(DataFlow.Capture);
    public static List<AudioDevice> Outputs() => List(DataFlow.Render);

    static List<AudioDevice> List(DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        string? def = null;
        try
        {
            using var d = e.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            def = d.ID;
        }
        catch (COMException) { /* no default device */ }
        return e.EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(d => { using (d) return new AudioDevice(d.ID, d.FriendlyName, d.ID == def); })
            .ToList();
    }

    /// False for a device that is unplugged, disabled or gone.
    internal static bool IsActive(string id)
    {
        try
        {
            using var d = Get(id, DataFlow.Render);
            return d.State == DeviceState.Active;
        }
        catch (COMException)
        {
            return false;
        }
    }

    internal static MMDevice Get(string? id, DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        return id is null ? e.GetDefaultAudioEndpoint(flow, Role.Multimedia) : e.GetDevice(id);
    }
}

/// A microphone (WASAPI shared mode). follow, fallback: see WasapiSource.
public sealed class MicrophoneSource(string? deviceId, Func<string?, string?>? follow = null, bool fallback = true)
    : WasapiSource(deviceId, DataFlow.Capture, loopback: false, follow, fallback);

/// Everything an output device plays (WASAPI loopback, post-mix). It captures the call audio
/// that conferencing apps exclude from per-app capture. follow: see WasapiSource.
public sealed class LoopbackSource(string? deviceId, Func<string?, string?>? follow = null)
    : WasapiSource(deviceId, DataFlow.Render, loopback: true, follow);

/// One WASAPI capture stream as mono float32 at the device's mix rate: the engine downmixes;
/// resampling stays ours (TrackRecorder). The capture thread runs under MMCSS "Pro Audio", so
/// inference on the CPU cannot starve it.
///
/// Loopback delivers no packets while nothing plays, so for loopback the gaps are filled with
/// silence by the clock: the track keeps the recording's timeline and stays aligned with the
/// microphone.
///
/// A microphone delivers packets all the time, even silent ones. When they stop (WASAPI ended
/// the stream: the device was reset, reconfigured or taken over by another app), the device is
/// reopened every couple of seconds until it works again; the gap becomes silence, so the track
/// stays aligned. A loopback stream that ends is reopened the same way (no packets is normal for
/// it, so only the end counts). A device that is gone gives way to the default one.
///
/// The clock is the time the computer was awake: a suspension leaves no gap to fill.
///
/// follow: asked every 2 s which device to capture now, given the current one (a meeting app's
/// own device, which changes when a headset connects); a different answer moves the capture to
/// it, the gap becoming silence. Without it, a source opened on the default device (null) moves
/// with Windows' default; one opened on a chosen device stays on it (while a chosen output is
/// unplugged it moves with the default, and goes back to it when it returns).
///
/// fallback false: the default device never takes over one that is gone.
public abstract class WasapiSource(string? deviceId, DataFlow flow, bool loopback, Func<string?, string?>? follow = null, bool fallback = true) : ICaptureSource
{
    readonly Func<string?, string?>? follow = follow
        ?? (deviceId is null ? _ => AppAudioDevices.Default(flow == DataFlow.Capture)
            : loopback ? _ => DeviceChoice.Output(deviceId, AudioDevices.IsActive, () => AppAudioDevices.Default(capture: false))
            : null);
    string? currentId = deviceId;
    Timer? followTimer;

    WasapiRecorder? recorder;
    readonly StreamHealth health = new(loopback, () => AwakeClock.Now);
    TimeSpan startedAt;
    TimeSpan Elapsed => AwakeClock.Now - startedAt;
    int streams; // the current one: an older stream's end says nothing about it
    readonly Lock gate = new();
    readonly Lock restartGate = new();
    long delivered;
    bool resumed;
    volatile bool running;
    Timer? gapTimer;

    public string Name { get; private set; } = "";
    public string? DeviceId => currentId;
    public int SampleRate { get; private set; }
    public event Action<float[]>? Samples;

    public bool Stalled => running && health.Stalled;

    public void Start()
    {
        using var device = AudioDevices.Get(currentId, flow);
        currentId = device.ID;
        Name = device.FriendlyName;
        using (var client = device.CreateAudioClient()) SampleRate = client.MixFormat.SampleRate;
        delivered = 0;
        startedAt = AwakeClock.Now;
        health.Opening();
        running = true;
        try
        {
            recorder = OpenAndStart(device);
            health.Opened();
        }
        catch (Exception e)
        {
            running = false;
            var message = $"{Name}: {e.Message}";
            throw e is AudioRefusedException ? new AudioRefusedException(message, e) : new InvalidOperationException(message, e);
        }
        gapTimer = new Timer(_ => Watch(), null, 250, 250);
        if (follow is not null) followTimer = new Timer(_ => Follow(), null, 2000, 2000);
    }

    int following;
    string? refusedId;
    TimeSpan refusedAt;

    void Follow()
    {
        if (!running || Interlocked.Exchange(ref following, 1) == 1) return;
        try
        {
            string? want;
            try
            {
                want = follow!(currentId);
            }
            catch (Exception e) when (e is COMException or InvalidOperationException)
            {
                return;
            }
            if (want is null || want == currentId) return;
            if (want == refusedId && Elapsed - refusedAt < TimeSpan.FromSeconds(30)) return;
            CaptureLog.Write?.Invoke($"{Name}: following the device in use");
            Reopen(want);
        }
        finally
        {
            Volatile.Write(ref following, 0);
        }
    }

    /// The stream, always at the rate of the first start (the resampler after it is set up for
    /// that rate). First as mono float, which the engine converts to; some drivers (Bluetooth
    /// headsets among them) refuse that conversion with E_INVALIDARG, so then in the device's own
    /// format, which OnData downmixes.
    WasapiRecorder OpenAndStart(MMDevice device)
    {
        var mono = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1);
        return StreamOpening.Open(Name, Attempt(device, mono, null), () =>
        {
            WaveFormat mix;
            using (var client = device.CreateAudioClient()) mix = client.MixFormat;
            return mix.SampleRate == SampleRate && RawSamples.Supports(mix) ? Attempt(device, mix, mix) : null;
        });
    }

    StreamAttempt<WasapiRecorder> Attempt(MMDevice device, WaveFormat format, WaveFormat? own) => new(format.ToString(), () =>
    {
        native = own;
        var r = Open(device, format);
        try
        {
            r.StartRecording();
        }
        catch
        {
            r.DataAvailable -= OnData;
            r.Dispose();
            throw;
        }
        if (own is not null) CaptureLog.Write?.Invoke($"{Name}: capturing as {own}");
        return r;
    });

    /// The capture format when it is the device's own one; null when it is mono float.
    volatile WaveFormat? native;

    WasapiRecorder Open(MMDevice device, WaveFormat format)
    {
        var builder = new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithSharedMode()
            .WithFormat(format)
            .WithMmcssThreadPriority("Pro Audio");
        if (loopback) builder = builder.WithLoopbackCapture();
        var r = builder.Build();
        r.DataAvailable += OnData;
        var stream = Interlocked.Increment(ref streams);
        r.RecordingStopped += (_, _) =>
        {
            if (!running || stream != Volatile.Read(ref streams)) return;
            health.Ended();
            CaptureLog.Write?.Invoke($"{Name}: the stream ended by itself");
        };
        return r;
    }

    void Watch()
    {
        if (!running) return;
        // silence for the time without audio (a loopback's is normal), then a new attempt every 2 s
        if (loopback) FillUpTo(Elapsed, slackSeconds: 0.2);
        else if (Stalled) FillUpTo(Elapsed, slackSeconds: 0.5);
        if (health.TakeReopen()) Reopen(currentId);
    }

    void Reopen(string? id)
    {
        lock (restartGate)
        {
            if (!running) return;
            if (id == currentId)
                CaptureLog.Write?.Invoke($"{Name}: no audio for {health.Quiet.TotalSeconds:0.0} s, reopening the device");
            try
            {
                if (recorder is not null)
                {
                    recorder.DataAvailable -= OnData;
                    recorder.Dispose();
                    recorder = null;
                }
            }
            catch (Exception e)
            {
                CaptureLog.Write?.Invoke($"{Name}: closing the old stream failed: {e.Message}");
            }
            try
            {
                MMDevice device;
                try
                {
                    device = AudioDevices.Get(id, flow);
                    // an unplugged device is still found by its id
                    if (id is not null && device.State != DeviceState.Active)
                    {
                        device.Dispose();
                        if (!fallback) throw new InvalidOperationException("the device is gone");
                        device = AudioDevices.Get(null, flow);
                    }
                }
                catch (Exception) when (id is not null && fallback)
                {
                    device = AudioDevices.Get(null, flow); // unplugged: the default device takes over
                }
                using (device)
                {
                    lock (gate) resumed = true;
                    health.Opening();
                    recorder = OpenAndStart(device);
                    health.Opened();
                    CaptureLog.Write?.Invoke($"{Name}: reopened as {device.FriendlyName}");
                    currentId = device.ID;
                    Name = device.FriendlyName;
                }
            }
            catch (Exception e)
            {
                health.Ended();
                CaptureLog.Write?.Invoke($"{Name}: reopening failed: {e.Message}");
                if (id != currentId) (refusedId, refusedAt) = (id, Elapsed); // not again for a while
            }
        }
    }

    void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        var format = native;
        var mono = format is null
            ? (flags & AudioClientBufferFlags.Silent) != 0
                ? new float[buffer.Length / sizeof(float)]
                : MemoryMarshal.Cast<byte, float>(buffer).ToArray()
            : (flags & AudioClientBufferFlags.Silent) != 0
                ? new float[buffer.Length / format.BlockAlign]
                : RawSamples.ToMono(buffer, format);
        health.Packet();
        lock (gate)
        {
            if (loopback || resumed)
            {
                // packets resumed after a pause: the silence in between goes before them
                var missing = (long)(Elapsed.TotalSeconds * SampleRate) - mono.Length - delivered;
                if (missing > SampleRate / 10) Silence.Emit(missing, SampleRate, Emit);
                resumed = false;
            }
            Emit(mono);
        }
    }

    void FillUpTo(TimeSpan elapsed, double slackSeconds)
    {
        lock (gate)
        {
            var expected = (long)((elapsed.TotalSeconds - slackSeconds) * SampleRate);
            Silence.Emit(expected - delivered, SampleRate, Emit);
        }
    }

    void Emit(float[] samples)
    {
        delivered += samples.Length;
        Samples?.Invoke(samples);
    }

    public void Stop()
    {
        var stalled = Stalled;
        running = false;
        gapTimer?.Dispose();
        gapTimer = null;
        followTimer?.Dispose();
        followTimer = null;
        lock (restartGate)
        {
            try
            {
                recorder?.StopRecording();
            }
            catch (Exception e)
            {
                CaptureLog.Write?.Invoke($"{Name}: stop failed: {e.Message}");
            }
        }
        // the silent tail up to Stop (a microphone that died before it, too)
        if (loopback || stalled) FillUpTo(Elapsed, slackSeconds: 0);
    }

    public void Dispose()
    {
        gapTimer?.Dispose();
        followTimer?.Dispose();
        if (recorder is not null)
        {
            recorder.DataAvailable -= OnData;
            recorder.Dispose();
            recorder = null;
        }
    }
}
