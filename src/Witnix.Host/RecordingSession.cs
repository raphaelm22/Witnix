using System.Text.Json.Nodes;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.Host;

/// The wall clock and the one that stops while the computer is suspended (tests move them).
sealed record Clocks(Func<DateTime> UtcNow, Func<TimeSpan> Awake);

/// One recording, from Start to Stop. The folder gets a provisional metadata.json at once (no
/// stopped_at): the recording is never mistaken for a crash orphan, and if the Host dies it is
/// recovered on the next start.
sealed class RecordingSession : IAsyncDisposable
{
    readonly RecordingCapture capture;
    // as it was at Start, for the part's place in the audio: what is saved is changed on disk
    readonly RecordingMetadata metadata;
    readonly string? partDirectory;
    readonly Timer levelTimer;
    float micPeak, systemPeak;
    // the stretches recorded between pauses: clock times, and where each starts in this
    // session's audio (seconds)
    readonly List<(DateTime StartedAt, DateTime? StoppedAt, double Offset)> stretches = [];
    DateTime? pausedAtUtc;
    TimeSpan pausedFor;
    readonly Lock pauses = new(); // a pause, by hand or a suspension, against another
    readonly SuspendDetector suspended;
    readonly Func<DateTime> utcNow;
    // when the stop was asked for: a Stop run again after it failed ends the recording there
    DateTime? stopAsked;
    TimeSpan stopAskedAwake;
    readonly Func<TimeSpan> awake;
    // how long the tracks went on after that, cut from their end: by the clock that stops while
    // the computer sleeps, as they do
    TimeSpan? overrun;

    public RecordingFolder Folder { get; }
    public DateTime StartedUtc { get; }

    /// Recording another part of a meeting already recorded (it was paused and continued).
    public bool IsContinuation => partDirectory is not null;

    /// Where the tracks being written are: the recording's folder, or the part's inside it.
    public string CaptureDirectory => partDirectory ?? Folder.Directory;

    /// Where this part starts in the recording's audio, in seconds (0 for a new recording).
    public double Offset => metadata.Parts[^1].Offset;
    public bool SystemSilent => capture.SystemSilent;
    public bool MicStalled => capture.MicStalled;
    public bool SystemStalled => capture.SystemStalled;
    public DiskWrite DiskWrite => capture.AudioLost ? DiskWrite.Lost : capture.WriteFailing ? DiskWrite.Retrying : DiskWrite.Ok;

    ICaptureSource? micSource, systemSource;

    /// The microphone and the output captured now (they follow a meeting app to another device);
    /// null for per-app capture or none.
    public AudioEndpoint? Mic => Endpoint(micSource);
    public AudioEndpoint? Output => Endpoint(systemSource);

    static AudioEndpoint? Endpoint(ICaptureSource? s) => s?.DeviceId is { } id ? new AudioEndpoint(id, s.Name, false) : null;

    RecordingSession(RecordingFolder folder, RecordingCapture capture, RecordingMetadata metadata, string? partDirectory, Action<LevelUpdate> levels,
        Clocks clocks)
    {
        utcNow = clocks.UtcNow;
        awake = clocks.Awake;
        suspended = new SuspendDetector(clocks.UtcNow, clocks.Awake);
        Folder = folder;
        this.partDirectory = partDirectory;
        this.capture = capture;
        this.metadata = metadata;
        StartedUtc = utcNow();
        stretches.Add((metadata.Parts[^1].StartedAt, null, 0));
        capture.Level += l =>
        {
            if (l.Track == "system") systemPeak = Math.Max(systemPeak, l.Peak);
            else micPeak = Math.Max(micPeak, l.Peak);
        };
        // the meters get at most 20 updates a second, whatever the device packet rate
        levelTimer = new Timer(HostLog.Guarded("levels", () =>
        {
            // taken and cleared at once: a peak that comes in between is for the next update
            levels(new LevelUpdate(Interlocked.Exchange(ref micPeak, 0), Interlocked.Exchange(ref systemPeak, 0)));
        }), null, 50, 50);
    }

    /// The folder a continued part is captured into, inside the recording's: the tracks are
    /// joined to the recording's at Stop. Its files are the capture's usual ones.
    static Func<string?, string?>? Follow(string? app, bool capture) =>
        app is null ? null : current => Native.AppAudioDevices.ForMeeting(app, capture, current);

    public static string PartDirectory(RecordingFolder folder, int part) => folder.PathOf($"part_{part}");

    /// meetingApp: a meeting app (MeetingApps name) whose microphone and output the recording
    /// follows while it runs (an automatic recording), when the app moves to another device.
    /// meetingMic: the microphone when the meeting decides when it is open, in place of the first.
    public static RecordingSession Start(string recordingsDir, StartRecording request, Action<LevelUpdate> levels, string? meetingApp = null,
        Func<(ICaptureSource? System, List<ICaptureSource> Mics)>? sources = null, Clocks? clocks = null,
        ICaptureSource? meetingMic = null)
    {
        clocks ??= new Clocks(() => DateTime.UtcNow, () => AwakeClock.Now);
        var now = DateTime.Now;
        RecordingFolder folder;
        RecordingMetadata metadata;
        string? partDir = null;
        var offset = 0.0;
        string dir;
        if (request.ContinueDirectory is { } continued)
        {
            folder = new RecordingFolder(continued);
            metadata = folder.LoadMetadata() ?? throw new InvalidOperationException("The recording to continue has no metadata.");
            if (metadata.IsOpen) throw new InvalidOperationException("The recording to continue is still being recorded.");
            if (folder.AudioDeleted(retry: true)) throw new InvalidOperationException("The recording's audio was deleted: restore it from the Recycle Bin to continue it.");
            if (!folder.CanBeContinued(retry: true)) throw new InvalidOperationException("Only a recording with WAV audio can be continued.");
            WavJoiner.DeleteLeftovers(folder.Directory);
            partDir = PartDirectory(folder, metadata.Parts.Count + 1);
            FolderRemoval.TakeFolder(partDir); // one may be left, by a crash before any audio or a discard
            dir = partDir;
            offset = Length(folder) / (double)AudioFile.SpeechRate;
        }
        else
        {
            dir = Path.Combine(recordingsDir, RecordingFolder.NewName(now));
            for (var n = 2; Directory.Exists(dir); n++) dir = Path.Combine(recordingsDir, RecordingFolder.NewName(now) + "_" + n);
            Directory.CreateDirectory(dir);
            folder = new RecordingFolder(dir);
            metadata = RecordingMetadata.Start(folder, now);
        }

        var perApp = request.CaptureSystem && request.AppProcessIds is { Count: > 0 } && PerAppSupported;
        var (system, mics) = sources?.Invoke() ?? Devices(request, perApp, meetingApp);
        if (meetingMic is not null) mics[0] = meetingMic;

        var capture = new RecordingCapture(dir);
        try
        {
            capture.Start(system, mics);
        }
        catch
        {
            TryDelete(dir);
            throw;
        }
        if (partDir is not null)
        {
            metadata = RecordingStore.Update(folder, m => m.BeginPart(now, offset), metadata)!;
            HostLog.Write($"recording continued: {folder.Name}, part {metadata.Parts.Count}; mic {mics[0].Name}" + (system is null ? "" : $"; system {system.Name}"));
            return new RecordingSession(folder, capture, metadata, partDir, levels, clocks) { micSource = mics[0], systemSource = system };
        }
        // the fields the Python app writes at start; "legacy" is its name for device loopback
        metadata.Node["mic_device"] = mics[0].Name;
        metadata.Node["mic_device_2"] = mics.Count > 1 ? mics[1].Name : null;
        metadata.Node["loopback_device"] = system?.Name;
        metadata.Node["capture_mode"] = perApp ? "per_app" : "legacy";
        metadata.Node["app_pids"] = new JsonArray(perApp ? request.AppProcessIds!.Select(p => (JsonNode)JsonValue.Create(p)).ToArray() : []);
        RecordingStore.Update(folder, _ => { }, metadata);
        HostLog.Write($"recording started: {folder.Name}; mic {mics[0].Name} ({mics[0].SampleRate} Hz)"
            + (mics.Count > 1 ? $", mic 2 {mics[1].Name}" : "") + (system is null ? "" : $"; system {system.Name} ({system.SampleRate} Hz)"));
        return new RecordingSession(folder, capture, metadata, null, levels, clocks) { micSource = mics[0], systemSource = system };
    }

#if MACOS
    static bool PerAppSupported => true;
#else
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows10.0.19041")]
    static bool PerAppSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
#endif

    static (ICaptureSource? System, List<ICaptureSource> Mics) Devices(StartRecording request, bool perApp, string? meetingApp)
    {
        ICaptureSource? system = !request.CaptureSystem ? null
            : perApp && PerAppSupported ? new Native.ProcessLoopbackSource(request.AppProcessIds!, request.AppNames ?? "apps")
            : new Native.LoopbackSource(request.OutputDeviceId, Follow(meetingApp, capture: false));
        var mics = new List<ICaptureSource> { new Native.MicrophoneSource(request.MicDeviceId, Follow(meetingApp, capture: true)) };
        if (request.Mic2DeviceId is not null) mics.Add(new Native.MicrophoneSource(request.Mic2DeviceId));
        return (system, mics);
    }

    // the audio's length in frames: the combined track, or the longest one
    static long Length(RecordingFolder folder) =>
        folder.AudioPath("combined", retry: true) is { } c ? WavJoiner.Frames(c)
        : Math.Max(WavJoiner.Frames(folder.AudioPath("mic", retry: true)), WavJoiner.Frames(folder.AudioPath("system", retry: true)));

    /// Joins a stopped part's tracks after the recording's and closes the part: the folder is
    /// then one recording again, longer. Also what recovers a part a crash interrupted.
    /// `also` is saved with the part's end; `fallback` stands for a metadata.json that is gone.
    /// False when nothing was saved: without a fallback, the recording was deleted meanwhile.
    public static bool FinishPart(RecordingFolder folder, string partDir, IReadOnlyDictionary<string, string> partFiles, DateTime stoppedAt,
        Action<RecordingMetadata>? also = null, RecordingMetadata? fallback = null)
    {
        var metadata = folder.LoadMetadata() ?? fallback ?? throw new FileNotFoundException("The recording has no metadata.");
        WavJoiner.DeleteLeftovers(folder.Directory);
        var before = (long)Math.Round(metadata.Parts[^1].Offset * AudioFile.SpeechRate);
        var added = partFiles.TryGetValue("combined", out var pc) ? WavJoiner.Frames(pc) : partFiles.Values.Select(WavJoiner.Frames).DefaultIfEmpty(0).Max();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var joins = new List<(IReadOnlyList<(string? Path, long Frames)>, string)>();
        foreach (var (track, file) in new[] { ("mic", RecordingCapture.MicFile), ("system", RecordingCapture.SystemFile), ("combined", RecordingCapture.CombinedFile) })
        {
            var main = folder.AudioPath(track, retry: true);
            var part = partFiles.GetValueOrDefault(track);
            if (main is null && part is null) continue;
            var dest = main ?? folder.PathOf(file);
            joins.Add(([(main, before), (part, added)], dest));
            files[track] = dest;
        }
        // all tracks or none: if this fails the recording is as it was, and the part's audio is
        // still in its folder (the part stays open, and joins at the next start of the Host)
        WavJoiner.JoinAll(joins);
        var saved = RecordingStore.Update(folder, m =>
        {
            m.EndPart(stoppedAt, added / (double)AudioFile.SpeechRate, files);
            also?.Invoke(m);
        }, fallback);
        TryDelete(partDir);
        return saved is not null;
    }

    /// When it fires, Stop gives up on tracks whose writes are still failing.
    public CancellationToken GiveUp { set => capture.GiveUp = value; }

    public void SetMicMuted(bool muted) => capture.SetMicMuted(muted);

    public DateTime? PausedAtUtc => pausedAtUtc;

    /// The time paused so far, the pause going on now excluded.
    public double PausedSeconds => pausedFor.TotalSeconds;

    /// What has been recorded, in seconds: the time since Start, less the pauses.
    public double Recorded(DateTime utcNow) =>
        (utcNow - StartedUtc - pausedFor - (pausedAtUtc is { } p ? utcNow - p : TimeSpan.Zero)).TotalSeconds;

    /// Recorded so far, by the session's own clock. A suspension not yet seen is counted out first.
    public double RecordedNow
    {
        get
        {
            CheckSuspension();
            return Recorded(utcNow());
        }
    }

    /// A suspension is a pause: nothing was captured, so it is out of the duration, and what
    /// comes after is a new stretch. Seen by comparing the clocks, so called every second.
    public void CheckSuspension()
    {
        lock (pauses)
        {
            var slept = suspended.Check();
            if (slept == TimeSpan.Zero) return;
            HostLog.Write($"the computer was suspended for {slept.TotalSeconds:0} s while recording {Folder.Name}");
            if (pausedAtUtc is not null) return; // already counted, by the pause going on
            var now = utcNow();
            stretches[^1] = stretches[^1] with { StoppedAt = (now - slept).ToLocalTime() };
            pausedFor += slept;
            stretches.Add((now.ToLocalTime(), null, Recorded(now)));
        }
    }

    /// Pauses or resumes; false when it already was. The paused time is cut out of the audio
    /// and, at Stop, each stretch between pauses is a part of the recording.
    public bool SetPaused(bool paused)
    {
        lock (pauses)
        {
            CheckSuspension(); // one not yet seen must not end up inside the pause as well
            if (paused == pausedAtUtc is not null) return false;
            var now = utcNow();
            if (paused)
            {
                capture.SetPaused(true);
                pausedAtUtc = now;
                stretches[^1] = stretches[^1] with { StoppedAt = now.ToLocalTime() };
                HostLog.Write($"recording paused: {Folder.Name}, {Recorded(now):0} s recorded");
            }
            else
            {
                pausedFor += now - pausedAtUtc!.Value;
                pausedAtUtc = null;
                stretches.Add((now.ToLocalTime(), null, Recorded(now)));
                capture.SetPaused(false);
                HostLog.Write($"recording resumed: {Folder.Name}");
            }
            return true;
        }
    }

    public void SetMicGain(float gain) => capture.SetMicGain(gain);

    /// The recording ends now, though its tracks may only close a moment later.
    public void AskStop()
    {
        if (stopAsked is not null) return;
        CheckSuspension(); // a suspension after the stop is no part of the recording
        stopAsked = utcNow();
        stopAskedAwake = awake();
    }

    /// Stops and mixes. Returns false (and deletes the folder) when the recording is shorter
    /// than minSeconds, as the Python app discards short recordings. keepSeconds: what of the
    /// recorded time to keep, the rest (after the meeting was over) is cut from the end.
    /// Can be run again after it threw, with the same arguments: it goes on from what is on disk,
    /// and a recording deleted meanwhile is not brought back (false).
    public async Task<bool> StopAsync(int minSeconds, double? keepSeconds = null)
    {
        await levelTimer.DisposeAsync();
        // only the first time may metadata.json be made from what was read at Start
        var first = overrun is null;
        var fallback = first ? metadata : null;
        AskStop();
        var utc = stopAsked!.Value;
        overrun ??= awake() - stopAskedAwake;
        var cut = keepSeconds is { } keep ? Math.Max(0, Recorded(utc) - keep) : 0;
        // paused, the tracks did not go on
        var late = overrun > TimeSpan.FromSeconds(0.25) && pausedAtUtc is null ? overrun.Value : TimeSpan.Zero;
        var files = await capture.StopAsync(TimeSpan.FromSeconds(cut) + late);
        var duration = cut > 0 ? keepSeconds!.Value : Recorded(utc);
        var stoppedAt = utc.ToLocalTime() - TimeSpan.FromSeconds(cut);
        // too short is judged by the time recorded: a disk that failed early must not get the rest deleted
        var recorded = duration;
        if (capture.AudioLost) duration = Math.Min(duration, capture.SecondsOnDisk);
        // a stretch resumed after the cut has nothing left in the audio
        var kept = stretches.Where((s, i) => i == 0 || s.Offset < duration).ToList();
        if (cut > 0) HostLog.Write($"{Folder.Name}: {cut:0} s after the meeting ended left out");
        if (partDirectory is not null)
        {
            if ((minSeconds > 0 && recorded < minSeconds) || files.Count == 0)
            {
                TryDelete(partDirectory); // too short to keep: the recording stays as it was
                RecordingStore.Update(Folder, m => m.DropPart(), fallback);
                return false;
            }
            RecordingMetadata? saved = null;
            if (!await Task.Run(() => FinishPart(Folder, partDirectory, files, stoppedAt, m => (saved = m).SplitLastPart(kept), fallback))) return false;
            HostLog.Write($"recording continued and stopped: {Folder.Name}, part {saved!.Parts.Count} {duration:0} s, {saved.Duration:0} s in all");
            return true;
        }
        if (minSeconds > 0 && recorded < minSeconds)
        {
            TryDelete(Folder.Directory);
            return false;
        }
        var stopped = RecordingStore.Update(Folder, m =>
        {
            m.Stop(stoppedAt, duration, files);
            m.SplitLastPart(kept);
        }, fallback);
        if (stopped is null) return false;
        HostLog.Write($"recording stopped: {Folder.Name}, {duration:0} s; " + string.Join(", ", files.Select(f => $"{f.Key} {new FileInfo(f.Value).Length / 1024} KB")));
        return true;
    }

    internal static void TryDelete(string dir)
    {
        FolderRemoval.DiscardFolder(dir); // metadata first, and what a sync client holds is removed later
    }

    public async ValueTask DisposeAsync()
    {
        await levelTimer.DisposeAsync();
        await capture.DisposeAsync();
    }
}
