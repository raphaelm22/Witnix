using System.Diagnostics;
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

    internal static MMDevice Get(string? id, DataFlow flow)
    {
        using var e = new MMDeviceEnumerator();
        return id is null ? e.GetDefaultAudioEndpoint(flow, Role.Multimedia) : e.GetDevice(id);
    }
}

/// A microphone (WASAPI shared mode).
public sealed class MicrophoneSource(string? deviceId) : WasapiSource(deviceId, DataFlow.Capture, loopback: false);

/// Everything an output device plays (WASAPI loopback, post-mix). It captures the call audio
/// that conferencing apps exclude from per-app capture.
public sealed class LoopbackSource(string? deviceId) : WasapiSource(deviceId, DataFlow.Render, loopback: true);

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
/// stays aligned.
public abstract class WasapiSource(string? deviceId, DataFlow flow, bool loopback) : ICaptureSource
{
    const long StallMs = 3000;

    WasapiRecorder? recorder;
    readonly Stopwatch clock = new();
    readonly Lock gate = new();
    readonly Lock restartGate = new();
    long delivered;
    long lastPacketMs;
    bool resumed;
    volatile bool running, ended;
    Timer? gapTimer;

    public string Name { get; private set; } = "";
    public int SampleRate { get; private set; }
    public event Action<float[]>? Samples;

    public bool Stalled => running && !loopback && (ended || clock.ElapsedMilliseconds - Interlocked.Read(ref lastPacketMs) > StallMs);

    public void Start()
    {
        using var device = AudioDevices.Get(deviceId, flow);
        Name = device.FriendlyName;
        using (var client = device.CreateAudioClient()) SampleRate = client.MixFormat.SampleRate;
        delivered = 0;
        clock.Restart();
        running = true;
        try
        {
            recorder = OpenAndStart(device);
        }
        catch (Exception e)
        {
            running = false;
            var message = $"{Name}: {e.Message}";
            throw e is AudioRefusedException ? new AudioRefusedException(message, e) : new InvalidOperationException(message, e);
        }
        gapTimer = new Timer(_ => Watch(), null, 250, 250);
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
        r.RecordingStopped += (_, _) =>
        {
            if (!running) return;
            ended = true;
            CaptureLog.Write?.Invoke($"{Name}: the stream ended by itself");
        };
        return r;
    }

    long lastAttemptMs = -10_000;

    void Watch()
    {
        if (!running) return;
        if (loopback)
        {
            FillUpTo(clock.Elapsed, slackSeconds: 0.2);
            return;
        }
        if (!Stalled) return;
        // silence for the time without audio, then a new attempt every 2 s
        FillUpTo(clock.Elapsed, slackSeconds: 0.5);
        if (clock.ElapsedMilliseconds - lastAttemptMs >= 2000)
        {
            lastAttemptMs = clock.ElapsedMilliseconds;
            Reopen();
        }
    }

    void Reopen()
    {
        lock (restartGate)
        {
            if (!running) return;
            CaptureLog.Write?.Invoke($"{Name}: no audio for {(clock.ElapsedMilliseconds - Interlocked.Read(ref lastPacketMs)) / 1000.0:0.0} s, reopening the device");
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
                    device = AudioDevices.Get(deviceId, flow);
                }
                catch (Exception) when (deviceId is not null)
                {
                    device = AudioDevices.Get(null, flow); // unplugged: the default device takes over
                }
                using (device)
                {
                    lock (gate) resumed = true;
                    ended = false;
                    Interlocked.Exchange(ref lastPacketMs, clock.ElapsedMilliseconds); // give it time to deliver
                    recorder = OpenAndStart(device);
                    CaptureLog.Write?.Invoke($"{Name}: reopened as {device.FriendlyName}");
                }
            }
            catch (Exception e)
            {
                CaptureLog.Write?.Invoke($"{Name}: reopening failed: {e.Message}");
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
        Interlocked.Exchange(ref lastPacketMs, clock.ElapsedMilliseconds);
        lock (gate)
        {
            if (loopback || resumed)
            {
                // packets resumed after a pause: the silence in between goes before them
                var expected = (long)(clock.Elapsed.TotalSeconds * SampleRate) - mono.Length;
                if (expected - delivered > SampleRate / 10) Emit(new float[expected - delivered]);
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
        var stalled = Stalled;
        running = false;
        gapTimer?.Dispose();
        gapTimer = null;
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
        if (loopback || stalled) FillUpTo(clock.Elapsed, slackSeconds: 0);
    }

    public void Dispose()
    {
        gapTimer?.Dispose();
        if (recorder is not null)
        {
            recorder.DataAvailable -= OnData;
            recorder.Dispose();
            recorder = null;
        }
    }
}
