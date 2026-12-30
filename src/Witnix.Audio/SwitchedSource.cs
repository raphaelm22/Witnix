namespace Witnix.Audio;

/// What a device delivered since it was opened: for how long it is open, when its first audio
/// came (null: none yet), how long ago the last audio and the last sound (anything but zeros)
/// came, and the loudest sample.
public readonly record struct Delivered(TimeSpan Open, TimeSpan? First, TimeSpan SinceAudio, TimeSpan SinceSound, float Peak);

/// A microphone that is closed and opened again inside a running recording. While closed, and
/// while a device opens, the track gets silence by the clock, so it stays aligned with the
/// others. Its rate is its own: it does not depend on a device that may not be open yet.
/// Closed on purpose it is not stalled, and nothing reopens it.
///
/// now: the time the computer was awake. Tick is to be called every so often.
public sealed class SwitchedSource(Func<TimeSpan> now) : ICaptureSource
{
    static readonly TimeSpan Slack = TimeSpan.FromSeconds(0.2);

    readonly Lock switching = new(); // the device
    readonly Lock gate = new();      // the samples' order and count; never held over a device call
    ICaptureSource? device;
    Action<float[]>? listener;
    StreamingResampler? convert;
    TimeSpan startedAt;
    long delivered;
    bool gap;
    int generation; // the current device: an older one's samples are dropped
    volatile bool running, failed;
    // of the current device, under gate
    TimeSpan openedAt, audioAt, soundAt;
    TimeSpan? firstAfter;
    float peak;

    public int SampleRate => 48000;
    public string Name => device?.Name ?? "meeting microphone";
    public string? DeviceId => device?.DeviceId;
    public bool Stalled => running && (failed || device?.Stalled == true);
    public event Action<float[]>? Samples;

    /// What the open device has delivered; null while none is open.
    public Delivered? Delivered
    {
        get
        {
            if (device is null) return null;
            lock (gate)
            {
                var t = now();
                return new(t - openedAt, firstAfter, t - audioAt, t - soundAt, peak);
            }
        }
    }

    public void Start()
    {
        startedAt = now();
        gap = true;
        running = true;
    }

    /// Opens a device in place of the current one. False when it could not be (it is Stalled then).
    /// No lock is held while the device opens, which can take long: a stop does not wait for it,
    /// and what opens after the stop is closed at once.
    public bool Open(Func<ICaptureSource> create)
    {
        int mine;
        lock (switching)
        {
            if (!running) return false;
            CloseDevice();
            mine = generation;
        }
        ICaptureSource? source = null;
        Action<float[]>? heard = null;
        try
        {
            var opening = source = create();
            lock (gate)
            {
                openedAt = audioAt = soundAt = now();
                (firstAfter, peak) = (null, 0);
            }
            heard = chunk => Take(opening, mine, chunk);
            source.Samples += heard;
            source.Start();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            CaptureLog.Write?.Invoke("opening the meeting microphone failed: " + e.Message);
            lock (gate) generation++;
            source?.Dispose();
            failed = true;
            return false;
        }
        lock (switching)
        {
            if (running)
            {
                (device, listener, failed) = (source, heard, false);
                return true;
            }
        }
        Shut(source, heard);
        return false;
    }

    public void Close()
    {
        lock (switching)
        {
            CloseDevice();
            failed = false;
        }
    }

    void CloseDevice()
    {
        if (device is not { } source) return;
        Stop(source); // what it still has is taken
        source.Samples -= listener;
        lock (gate)
        {
            generation++;
            if (convert?.Flush() is { Length: > 0 } tail) Emit(tail);
            convert = null;
            gap = true;
        }
        device = null;
        Dispose(source);
    }

    static void Shut(ICaptureSource source, Action<float[]>? heard)
    {
        Stop(source);
        source.Samples -= heard;
        Dispose(source);
    }

    static void Stop(ICaptureSource source)
    {
        try
        {
            source.Stop();
        }
        catch (Exception e)
        {
            CaptureLog.Write?.Invoke($"{source.Name}: stop failed: {e.Message}");
        }
    }

    static void Dispose(ICaptureSource source)
    {
        try
        {
            source.Dispose();
        }
        catch (Exception e)
        {
            CaptureLog.Write?.Invoke($"{source.Name}: closing failed: {e.Message}");
        }
    }

    void Take(ICaptureSource source, int from, float[] chunk)
    {
        lock (gate)
        {
            if (!running || from != generation) return;
            Note(chunk);
            if (source.SampleRate != SampleRate)
                chunk = (convert ??= new StreamingResampler(source.SampleRate, SampleRate)).Process(chunk);
            // the first audio after a gap: the silence in between goes before it
            if (gap)
            {
                FillUpTo(now() - startedAt, chunk.Length);
                gap = false;
            }
            Emit(chunk);
        }
    }

    // with gate held
    void Note(float[] chunk)
    {
        var loudest = 0f;
        foreach (var x in chunk) loudest = Math.Max(loudest, Math.Abs(x));
        audioAt = now();
        firstAfter ??= audioAt - openedAt;
        if (loudest == 0) return;
        soundAt = audioAt;
        peak = Math.Max(peak, loudest);
    }

    /// Fills the time the microphone is closed with silence.
    public void Tick()
    {
        lock (switching)
            if (running && device is null)
                lock (gate)
                {
                    FillUpTo(now() - startedAt - Slack, 0);
                    gap = true;
                }
    }

    /// The silence owed up to this moment, while no device is delivering.
    public void CatchUp()
    {
        lock (gate)
            if (running && gap) FillUpTo(now() - startedAt, 0);
    }

    // with gate held
    void FillUpTo(TimeSpan elapsed, int coming) =>
        Silence.Emit((long)Math.Round(elapsed.TotalSeconds * SampleRate) - coming - delivered, SampleRate, Emit);

    void Emit(float[] samples)
    {
        delivered += samples.Length;
        Samples?.Invoke(samples);
    }

    public void Stop()
    {
        lock (switching)
        {
            if (!running) return;
            var elapsed = now() - startedAt;
            CloseDevice();
            lock (gate)
            {
                FillUpTo(elapsed, 0);
                running = false;
            }
        }
    }

    public void Dispose() => Stop();
}
