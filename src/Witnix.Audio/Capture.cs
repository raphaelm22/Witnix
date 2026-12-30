namespace Witnix.Audio;

/// One audio input (a microphone, the system loopback, an app). Delivers mono float samples at
/// its own rate from the device's thread.
public interface ICaptureSource : IDisposable
{
    string Name { get; }
    /// Known once started.
    int SampleRate { get; }
    event Action<float[]>? Samples;
    void Start();
    void Stop();

    /// Started, but no audio has arrived for a while (the device stopped or was taken over).
    bool Stalled => false;

    /// The audio device captured now (it can change while recording), when there is one.
    string? DeviceId => null;

    /// Delivers now what would only be delivered later (the silence of a closed device), for a
    /// pause, which drops samples by when they arrive.
    void CatchUp() { }
}

/// What the capture has to say about devices, for the Host's log.
public static class CaptureLog
{
    public static Action<string>? Write { get; set; }
}

/// Peak level of the last chunk of one track, for the meters.
public readonly record struct TrackLevel(string Track, float Peak);

/// source → gain and mute (microphones only) → stateful resampler to 16 kHz → ChunkWriter.
/// The device callback does arithmetic and a queue put, nothing else.
public sealed class TrackRecorder : IAsyncDisposable
{
    readonly ICaptureSource source;
    readonly string track;
    readonly bool isMicrophone;
    StreamingResampler? resampler;

    public ChunkWriter Writer { get; }
    public DateTime StartedAtUtc { get; private set; }
    public bool ReceivedAudio { get; private set; }
    public bool Stalled => source.Stalled;

    /// Microphone gain and mute. System audio is never gained or muted.
    public float Gain { get; set; } = 1;
    public bool Muted { get; set; }

    /// Paused: what the device delivers is dropped, so the paused time is not in the file; the
    /// device stays open, so resuming is instant.
    public bool Paused
    {
        get => paused;
        set
        {
            source.CatchUp(); // what is due before the change goes on this side of it
            paused = value;
        }
    }
    volatile bool paused;

    public event Action<TrackLevel>? Level;

    public TrackRecorder(ICaptureSource source, string track, string path, bool isMicrophone, bool held)
    {
        this.source = source;
        this.track = track;
        this.isMicrophone = isMicrophone;
        Writer = new ChunkWriter(path, AudioFile.SpeechRate, held, keepTrying: true);
        source.Samples += OnSamples;
    }

    public void Start()
    {
        StartedAtUtc = DateTime.UtcNow;
        source.Start();
    }

    void OnSamples(float[] chunk)
    {
        if (paused)
        {
            Level?.Invoke(new TrackLevel(track, 0));
            return;
        }
        resampler ??= new StreamingResampler(source.SampleRate, AudioFile.SpeechRate);
        if (isMicrophone)
        {
            // gain first, clipped so nothing wraps; mute wins over gain
            if (Gain != 1)
                for (var i = 0; i < chunk.Length; i++) chunk[i] = Math.Clamp(chunk[i] * Gain, -1f, 1f);
            if (Muted) Array.Clear(chunk);
        }
        float peak = 0;
        foreach (var x in chunk) peak = Math.Max(peak, Math.Abs(x));
        if (peak > 0) ReceivedAudio = true;
        Writer.Put(resampler.Process(chunk));
        Level?.Invoke(new TrackLevel(track, peak));
    }

    public ValueTask DisposeAsync() => CloseAsync(default);

    /// The source is stopped before the first wait. giveUp: see ChunkWriter.CloseAsync.
    public async ValueTask CloseAsync(CancellationToken giveUp)
    {
        try { source.Stop(); } catch (Exception) { /* a device unplugged mid-recording must not lose the other tracks */ }
        source.Samples -= OnSamples;
        if (resampler is not null) Writer.Put(resampler.Flush());
        await Writer.CloseAsync(giveUp);
        source.Dispose();
    }
}

/// A recording's capture: system audio and one or two microphones, each streamed to its own
/// track file, then mixed at Stop. System audio starts first, so a failure there never leaves a
/// microphone running; the microphones get leading silence equal to how much later they started.
public sealed class RecordingCapture : IAsyncDisposable
{
    public const string MicFile = "mic_audio.wav";
    public const string Mic1RawFile = "mic1_raw.wav";
    public const string Mic2RawFile = "mic2_raw.wav";
    public const string SystemFile = "system_audio.wav";
    public const string CombinedFile = "combined_audio.wav";
    static readonly TimeSpan MaxAlignment = TimeSpan.FromSeconds(30); // more is a clock anomaly

    readonly string directory;
    TrackRecorder? system;
    readonly List<TrackRecorder> mics = [];

    public RecordingCapture(string directory) => this.directory = directory;

    public IEnumerable<TrackRecorder> Tracks => (system is null ? [] : new[] { system }).Concat(mics);

    /// True when system capture was requested and nothing but silence arrived (Teams and Zoom
    /// exclude their call audio from per-app capture: the device loopback works for them).
    public bool SystemSilent => system is { ReceivedAudio: false };

    /// A microphone stopped delivering audio (it is being reopened meanwhile).
    public bool MicStalled => mics.Any(m => m.Stalled);

    /// The system audio stopped coming (its device is being reopened meanwhile).
    public bool SystemStalled => system?.Stalled ?? false;

    /// A track's file cannot be written: its audio waits for the disk.
    public bool WriteFailing => Tracks.Any(t => t.Writer.Failing);

    /// A track dropped audio it could not write.
    public bool AudioLost => Tracks.Any(t => t.Writer.Lost);

    /// The length of the longest track on disk.
    public double SecondsOnDisk => Tracks.Select(t => t.Writer.FramesWritten).DefaultIfEmpty(0).Max() / (double)AudioFile.SpeechRate;

    public event Action<TrackLevel>? Level;

    /// When it fires, Stop gives up on a track whose writes are still failing (without it, each
    /// track's own limit).
    public CancellationToken GiveUp { get; set; }

    public void Start(ICaptureSource? systemSource, IReadOnlyList<ICaptureSource> micSources)
    {
        try
        {
            if (systemSource is not null)
            {
                system = new TrackRecorder(systemSource, "system", Path.Combine(directory, SystemFile), isMicrophone: false, held: false);
                system.Level += l => Level?.Invoke(l);
                system.Start();
            }
            for (var i = 0; i < micSources.Count; i++)
            {
                var file = micSources.Count == 1 ? MicFile : (i == 0 ? Mic1RawFile : Mic2RawFile);
                var mic = new TrackRecorder(micSources[i], i == 0 ? "mic" : "mic2", Path.Combine(directory, file), isMicrophone: true, held: true);
                mic.Level += l => Level?.Invoke(l);
                mics.Add(mic);
                mic.Start();
                mic.Writer.Release(PrepadFrames(mic.StartedAtUtc));
            }
        }
        catch
        {
            AbortAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    int PrepadFrames(DateTime micStart)
    {
        if (system is null) return 0;
        var delta = micStart - system.StartedAtUtc;
        return delta <= TimeSpan.Zero || delta > MaxAlignment ? 0 : (int)(delta.TotalSeconds * AudioFile.SpeechRate);
    }

    public void SetMicGain(float gain)
    {
        foreach (var m in mics) m.Gain = gain;
    }

    public void SetMicMuted(bool muted)
    {
        foreach (var m in mics) m.Muted = muted;
    }

    /// Every track at once, so they stay in step.
    public void SetPaused(bool paused)
    {
        foreach (var t in Tracks) t.Paused = paused;
    }

    /// Stops every track (each step guarded, so one failing device never costs the others),
    /// mixes two microphones into mic_audio.wav and everything into combined_audio.wav.
    /// Returns {"mic"|"system"|"combined": path} for the files that exist. `cut`: how much of the
    /// end is left out of every track (what was captured after the meeting was over).
    public async Task<Dictionary<string, string>> StopAsync(TimeSpan cut = default)
    {
        // together: the sources all stop now, and the waits for a failing disk do not add up
        await Task.WhenAll(Tracks.Select(CloseAsync).ToList());
        if (cut > TimeSpan.Zero) Cut(cut);
        return FinishTracks(directory);
    }

    async Task CloseAsync(TrackRecorder t)
    {
        try { await t.CloseAsync(GiveUp); }
        catch (Exception e) { CaptureLog.Write?.Invoke($"closing {Path.GetFileName(t.Writer.Path)} failed: {e.Message}"); }
    }

    /// The tracks a capture left in a folder, made into the recording's files: two microphones
    /// into mic_audio.wav, then everything into combined_audio.wav. Stop does it, and so does
    /// recovery over what a crash left, so it can be run again over its own work. A track that
    /// is not a WAV is left out and stays where it is; a disk that refuses throws.
    public static Dictionary<string, string> FinishTracks(string directory)
    {
        foreach (var file in new[] { MicFile, Mic1RawFile, Mic2RawFile, SystemFile })
            CompleteHeader(Path.Combine(directory, file));
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var mic = Path.Combine(directory, MicFile);
        var raw = new[] { Mic1RawFile, Mic2RawFile }.Select(f => Path.Combine(directory, f)).Where(IsTrack).ToList();
        // mic_audio.wav is put there whole: when it is there, the raw tracks are already in it
        if (raw.Count > 0 && !IsTrack(mic))
        {
            // a lone one only changes name: a copy could be lost to a power cut, its original already deleted
            if (raw.Count == 1) File.Move(raw[0], mic, overwrite: true);
            else WavMixer.Mix(raw, mic, WavMixer.Normalize.IfClipping);
        }
        if (IsTrack(mic))
        {
            foreach (var r in raw.Where(File.Exists))
                if (WavJoiner.Frames(r) <= WavJoiner.Frames(mic)) File.Delete(r);
            files["mic"] = mic;
        }
        var sys = Path.Combine(directory, SystemFile);
        if (IsTrack(sys)) files["system"] = sys;
        var combined = Path.Combine(directory, CombinedFile);
        if (WavMixer.Mix(files.Values.ToList(), combined, WavMixer.Normalize.Always)) files["combined"] = combined;
        return files;
    }

    /// A crash leaves a track's header up to a few seconds behind its audio: it is brought up
    /// to what is in the file, so that the mix holds all of it.
    static void CompleteHeader(string path)
    {
        if (!IsTrack(path)) return;
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var frames = WavJoiner.Frames(path);
        var head = new byte[44];
        f.ReadExactly(head);
        // only the capture's own 44-byte header, a last half sample aside
        if (f.Length - head.Length - frames * 2 is not (0 or 1)) return;
        var complete = WavJoiner.Header(frames);
        if (head.AsSpan().SequenceEqual(complete)) return;
        using var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        output.Write(complete);
    }

    /// True for a track file as the capture writes them.
    public static bool IsTrack(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            WavJoiner.Frames(path);
            return true;
        }
        // the second is a header cut short in the middle of a chunk
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException)
        {
            CaptureLog.Write?.Invoke($"{path} is not readable audio and was left out: {e.Message}");
            return false;
        }
    }

    // the tracks end together, so the same moment is as far from the end of the longest one
    void Cut(TimeSpan cut)
    {
        var tracks = Tracks.Where(t => File.Exists(t.Writer.Path)).ToList();
        if (tracks.Count == 0) return;
        // of all of them, so that a cut run again, a track already mixed away, cuts no further
        var keep = Tracks.Max(t => t.Writer.FramesCaptured) - (long)(cut.TotalSeconds * AudioFile.SpeechRate);
        foreach (var t in tracks) ChunkWriter.Truncate(t.Writer.Path, keep);
    }

    async ValueTask AbortAsync()
    {
        foreach (var t in Tracks.ToList())
        {
            try
            {
                await t.DisposeAsync();
                if (File.Exists(t.Writer.Path)) File.Delete(t.Writer.Path);
            }
            catch (Exception) { }
        }
    }

    public async ValueTask DisposeAsync() => await AbortAsync();
}
