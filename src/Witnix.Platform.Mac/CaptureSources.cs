using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Witnix.Audio;

namespace Witnix.Platform.Mac;

/// A microphone, through Core Audio. follow: see MacSource.
public sealed class MicrophoneSource(string? deviceId, Func<string?, string?>? follow = null, bool fallback = true)
    : MacSource(deviceId, follow ?? (deviceId is null ? _ => AppAudioDevices.Default(capture: true) : null), fallback: fallback)
{
    bool asked;

    protected override unsafe Opened Open(string? id, nint context)
    {
        // only before the first start: a recording already going on never waits for an answer
        if (!asked && Native.MicAccess() == 0) throw new AudioRefusedException("microphone access is off for Witnix in System Settings > Privacy & Security", new UnauthorizedAccessException());
        asked = true;
        var handle = Native.MicOpen(id, &OnSamples, context, out var rate, out var uid, out var name, out var error);
        return handle == 0 ? throw new InvalidOperationException(Native.Take(error)) : new Opened(handle, rate, Native.Take(uid), Native.Take(name) ?? "");
    }
}

/// Everything the Mac plays, through a process tap. With a device, only what plays on it; with
/// none, or following a meeting app, all outputs: the call is in it wherever the app moves to.
public sealed class LoopbackSource(string? deviceId, Func<string?, string?>? follow = null)
    : MacSource(follow is null ? deviceId : null, _ => AppAudioDevices.Default(capture: false), followsDefault: follow is not null || deviceId is null)
{
    readonly string? chosen = follow is null ? deviceId : null;

    protected override Opened Open(string? id, nint context)
    {
        var outputs = AudioDevices.Outputs();
        // a chosen output that was unplugged: what plays moved to another one
        var device = chosen is not null && outputs.Any(o => o.Id == chosen) ? chosen : null;
        var shown = outputs.FirstOrDefault(o => device is null ? o.IsDefault : o.Id == device);
        return Tap([], device, context) with { Id = shown?.Id, Name = shown?.Name ?? "macOS" };
    }
}

/// Per-app capture: what the chosen processes play, mixed by macOS.
public sealed class ProcessLoopbackSource(IReadOnlyList<int> processIds, string name)
    : MacSource(null, _ => AppAudioDevices.Default(capture: false), followsDefault: true)
{
    // the app, not only its processes of now: a browser's audio helper can be replaced by another
    readonly HashSet<string> bundles = AudioProcess.All().Where(p => processIds.Contains(p.Pid)).Select(p => p.Bundle).ToHashSet();
    HashSet<int> tapped = [];

    protected override Opened Open(string? id, nint context)
    {
        var now = Processes();
        tapped = now.Count > 0 ? now : [.. processIds];
        return Tap([.. tapped], null, context) with { Id = null, Name = name };
    }

    HashSet<int> Processes() => AudioProcess.All().Where(p => bundles.Contains(p.Bundle)).Select(p => p.Pid).ToHashSet();

    /// The app has a process the tap does not get.
    protected override bool Outdated() => !Processes().IsSubsetOf(tapped);

    public override string? DeviceId => null;
}

/// One Core Audio capture stream as mono float32 at the device's rate.
///
/// The gaps (nothing delivered, a device reopened) are filled with silence by the clock, so the
/// track keeps the recording's timeline and stays aligned with the others. A stream that stops
/// delivering is reopened every couple of seconds until it works again.
///
/// follow: asked every 2 s which device to capture now, given the current one; a different answer
/// moves the capture to it. The stream's rate is the one of the first start (the resampler after
/// it is set up for that): another device's is converted to it.
public abstract unsafe class MacSource(string? deviceId, Func<string?, string?>? follow, bool followsDefault = true, bool fallback = true) : ICaptureSource
{
    const long StallMs = 3000;

    protected sealed record Opened(nint Handle, double Rate, string? Id, string Name);

    readonly Stopwatch clock = new();
    readonly Lock gate = new();     // the samples' order and count
    readonly Lock opening = new();  // the native stream
    Opened? stream;
    GCHandle self;
    StreamingResampler? convert;
    string? currentId = deviceId;
    string? outputAtOpen;
    long delivered, lastPacketMs, lastAttemptMs;
    bool gap = true;                // from Start: opening takes a moment (or a permission to be given)
    int watching;
    volatile bool running;
    Timer? watch;
    long lastFollowMs, refusedAtMs;
    string? refusedId;

    public string Name { get; private set; } = "";
    public virtual string? DeviceId => currentId;
    public int SampleRate { get; private set; }
    public event Action<float[]>? Samples;

    public bool Stalled => running && clock.ElapsedMilliseconds - Interlocked.Read(ref lastPacketMs) > StallMs;

    /// Opens and starts the stream, delivering to OnSamples with this context.
    protected abstract Opened Open(string? id, nint context);

    /// Asked every 2 s: the stream no longer gets all it should, and is to be opened again.
    protected virtual bool Outdated() => false;

    bool RateChanged()
    {
        lock (opening) return stream is { } s && Native.CaptureRateChanged(s.Handle) != 0;
    }

    protected static Opened Tap(int[] pids, string? device, nint context)
    {
        var handle = Native.TapOpen(pids, pids.Length, device, &OnSamples, context, out var rate, out var error);
        return handle == 0 ? throw new InvalidOperationException(Native.Take(error)) : new Opened(handle, rate, null, "");
    }

    public void Start()
    {
        self = GCHandle.Alloc(this, GCHandleType.Weak);
        clock.Restart();
        try
        {
            lock (opening)
            {
                // samples wait for the rate to be known
                lock (gate) Adopt(Open(currentId, GCHandle.ToIntPtr(self)));
            }
        }
        catch
        {
            self.Free();
            throw;
        }
        watch = new Timer(_ => Watch(), null, 250, 250);
    }

    void Adopt(Opened s)
    {
        stream = s;
        if (SampleRate == 0) SampleRate = (int)Math.Round(s.Rate);
        var rate = (int)Math.Round(s.Rate);
        convert = rate == SampleRate ? null : new StreamingResampler(rate, SampleRate);
        currentId = s.Id;
        Name = s.Name;
        outputAtOpen = AppAudioDevices.Default(capture: false);
        Interlocked.Exchange(ref lastPacketMs, clock.ElapsedMilliseconds);
        running = true;
    }

    [UnmanagedCallersOnly]
    protected static void OnSamples(nint context, float* samples, int frames)
    {
        // an exception cannot cross into Core Audio's thread
        try
        {
            if (GCHandle.FromIntPtr(context).Target is MacSource s) s.OnData(new ReadOnlySpan<float>(samples, frames));
        }
        catch (Exception e)
        {
            CaptureLog.Write?.Invoke("samples lost: " + e.Message);
        }
    }

    void OnData(ReadOnlySpan<float> samples)
    {
        var mono = samples.ToArray();
        lock (gate)
        {
            if (!running) return;
            Interlocked.Exchange(ref lastPacketMs, clock.ElapsedMilliseconds);
            if (convert is not null) mono = convert.Process(mono);
            // samples again after a gap: the silence in between goes before them
            var expected = (long)(clock.Elapsed.TotalSeconds * SampleRate) - mono.Length;
            if (gap && expected - delivered > SampleRate / 10) Emit(new float[expected - delivered]);
            gap = false;
            Emit(mono);
        }
    }

    void Emit(float[] samples)
    {
        delivered += samples.Length;
        Samples?.Invoke(samples);
    }

    void FillUpTo(TimeSpan elapsed, double slackSeconds)
    {
        lock (gate)
        {
            var expected = (long)((elapsed.TotalSeconds - slackSeconds) * SampleRate);
            if (expected > delivered) Emit(new float[expected - delivered]);
        }
    }

    void Watch()
    {
        if (!running || Interlocked.Exchange(ref watching, 1) == 1) return;
        try
        {
            var now = clock.ElapsedMilliseconds;
            if (now - Interlocked.Read(ref lastPacketMs) > 500)
            {
                lock (gate) gap = true;
                FillUpTo(clock.Elapsed, slackSeconds: 0.5);
            }
            if (Stalled)
            {
                if (now - lastAttemptMs < 2000) return;
                lastAttemptMs = now;
                CaptureLog.Write?.Invoke($"{Name}: no audio for {(now - Interlocked.Read(ref lastPacketMs)) / 1000.0:0.0} s, reopening the device");
                Reopen(currentId);
                return;
            }
            if (RateChanged())
            {
                CaptureLog.Write?.Invoke($"{Name}: the device changed its sample rate");
                Reopen(currentId);
                return;
            }
            if (now - lastFollowMs < 2000) return;
            lastFollowMs = now;
            if (Outdated())
            {
                CaptureLog.Write?.Invoke($"{Name}: the app has new audio processes");
                Reopen(currentId);
                return;
            }
            if (follow is null) return;
            var want = follow(currentId);
            // a tap is clocked by the output that was the default when it was opened
            var current = this is MicrophoneSource ? currentId : outputAtOpen;
            if (want is null || want == current || !followsDefault && this is not MicrophoneSource) return;
            if (want == refusedId && now - refusedAtMs < 30_000) return;
            CaptureLog.Write?.Invoke($"{Name}: following the device in use");
            Reopen(want);
        }
        catch (Exception e)
        {
            CaptureLog.Write?.Invoke($"{Name}: {e.Message}");
        }
        finally
        {
            Volatile.Write(ref watching, 0);
        }
    }

    void Reopen(string? id)
    {
        lock (opening)
        {
            if (!running) return;
            var before = currentId;
            Close();
            lock (gate) gap = true;
            foreach (var candidate in id is null ? [null] : fallback ? new[] { id, null } : [id]) // unplugged: the default takes over
            {
                try
                {
                    lock (gate) Adopt(Open(candidate, GCHandle.ToIntPtr(self)));
                    CaptureLog.Write?.Invoke($"{Name}: reopened");
                    return;
                }
                catch (Exception e)
                {
                    CaptureLog.Write?.Invoke($"{Name}: reopening failed: {e.Message}");
                    if (candidate is not null && candidate != before) (refusedId, refusedAtMs) = (candidate, clock.ElapsedMilliseconds); // not again for a while
                }
            }
        }
    }

    // never with `gate` held: closing waits for the callback in progress, which takes it
    void Close()
    {
        var s = stream;
        stream = null;
        if (s is not null) Native.CaptureClose(s.Handle);
    }

    public void Stop()
    {
        if (!running) return;
        watch?.Dispose();
        watch = null;
        var elapsed = clock.Elapsed;
        var silentTail = elapsed.TotalMilliseconds - Interlocked.Read(ref lastPacketMs) > 500;
        lock (opening)
        {
            running = false;
            Close();
        }
        if (silentTail) FillUpTo(elapsed, slackSeconds: 0);
    }

    public void Dispose()
    {
        Stop();
        if (self.IsAllocated) self.Free();
        GC.SuppressFinalize(this);
    }
}
