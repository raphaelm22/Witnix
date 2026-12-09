using System.Text.Json.Nodes;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Platform.Windows;

namespace Witnix.Host;

/// One recording, from Start to Stop. The folder gets a provisional metadata.json at once (no
/// stopped_at): the recording is never mistaken for a crash orphan, and if the Host dies it is
/// recovered on the next start.
sealed class RecordingSession : IAsyncDisposable
{
    readonly RecordingCapture capture;
    readonly RecordingMetadata metadata;
    readonly string? partDirectory;
    readonly Timer levelTimer;
    float micPeak, systemPeak;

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

    ICaptureSource? micSource, systemSource;

    /// The microphone and the output captured now (they follow a meeting app to another device);
    /// null for per-app capture or none.
    public AudioEndpoint? Mic => Endpoint(micSource);
    public AudioEndpoint? Output => Endpoint(systemSource);

    static AudioEndpoint? Endpoint(ICaptureSource? s) => s?.DeviceId is { } id ? new AudioEndpoint(id, s.Name, false) : null;

    RecordingSession(RecordingFolder folder, RecordingCapture capture, RecordingMetadata metadata, string? partDirectory, Action<LevelUpdate> levels)
    {
        Folder = folder;
        this.partDirectory = partDirectory;
        this.capture = capture;
        this.metadata = metadata;
        StartedUtc = DateTime.UtcNow;
        capture.Level += l =>
        {
            if (l.Track == "system") systemPeak = Math.Max(systemPeak, l.Peak);
            else micPeak = Math.Max(micPeak, l.Peak);
        };
        // the meters get at most 20 updates a second, whatever the device packet rate
        levelTimer = new Timer(_ =>
        {
            levels(new LevelUpdate(micPeak, systemPeak));
            micPeak = systemPeak = 0;
        }, null, 50, 50);
    }

    /// The folder a continued part is captured into, inside the recording's: the tracks are
    /// joined to the recording's at Stop. Its files are the capture's usual ones.
    static Func<string?, string?>? Follow(string? app, bool capture) =>
        app is null ? null : current => AppAudioDevices.ForMeeting(app, capture, current);

    public static string PartDirectory(RecordingFolder folder, int part) => folder.PathOf($"part_{part}");

    /// meetingApp: a meeting app (MeetingApps name) whose microphone and output the recording
    /// follows while it runs (an automatic recording), when the app moves to another device.
    public static RecordingSession Start(string recordingsDir, StartRecording request, Action<LevelUpdate> levels, string? meetingApp = null)
    {
        var now = DateTime.Now;
        RecordingFolder folder;
        RecordingMetadata metadata;
        string? partDir = null;
        string dir;
        if (request.ContinueDirectory is { } continued)
        {
            folder = new RecordingFolder(continued);
            metadata = folder.ReadMetadata() ?? throw new InvalidOperationException("The recording to continue has no metadata.");
            if (metadata.IsOpen) throw new InvalidOperationException("The recording to continue is still being recorded.");
            if (!folder.CanBeContinued()) throw new InvalidOperationException("Only a recording with WAV audio can be continued.");
            WavJoiner.DeleteLeftovers(folder.Directory);
            partDir = PartDirectory(folder, metadata.Parts.Count + 1);
            if (Directory.Exists(partDir)) Directory.Delete(partDir, recursive: true); // left by a crash before any audio
            Directory.CreateDirectory(partDir);
            dir = partDir;
            metadata.BeginPart(now, Length(folder) / (double)AudioFile.SpeechRate);
        }
        else
        {
            dir = Path.Combine(recordingsDir, RecordingFolder.NewName(now));
            for (var n = 2; Directory.Exists(dir); n++) dir = Path.Combine(recordingsDir, RecordingFolder.NewName(now) + "_" + n);
            Directory.CreateDirectory(dir);
            folder = new RecordingFolder(dir);
            metadata = RecordingMetadata.Start(folder, now);
        }

        var perApp = request.CaptureSystem && request.AppProcessIds is { Count: > 0 } && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
        ICaptureSource? system = !request.CaptureSystem ? null
            : perApp && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? new ProcessLoopbackSource(request.AppProcessIds!, request.AppNames ?? "apps")
            : new LoopbackSource(request.OutputDeviceId, Follow(meetingApp, capture: false));
        var mics = new List<ICaptureSource> { new MicrophoneSource(request.MicDeviceId, Follow(meetingApp, capture: true)) };
        if (request.Mic2DeviceId is not null) mics.Add(new MicrophoneSource(request.Mic2DeviceId));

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
            folder.WriteMetadata(metadata);
            HostLog.Write($"recording continued: {folder.Name}, part {metadata.Parts.Count}; mic {mics[0].Name}" + (system is null ? "" : $"; system {system.Name}"));
            return new RecordingSession(folder, capture, metadata, partDir, levels) { micSource = mics[0], systemSource = system };
        }
        // the fields the Python app writes at start; "legacy" is its name for device loopback
        metadata.Node["mic_device"] = mics[0].Name;
        metadata.Node["mic_device_2"] = mics.Count > 1 ? mics[1].Name : null;
        metadata.Node["loopback_device"] = system?.Name;
        metadata.Node["capture_mode"] = perApp ? "per_app" : "legacy";
        metadata.Node["app_pids"] = new JsonArray(perApp ? request.AppProcessIds!.Select(p => (JsonNode)JsonValue.Create(p)).ToArray() : []);
        folder.WriteMetadata(metadata);
        HostLog.Write($"recording started: {folder.Name}; mic {mics[0].Name} ({mics[0].SampleRate} Hz)"
            + (mics.Count > 1 ? $", mic 2 {mics[1].Name}" : "") + (system is null ? "" : $"; system {system.Name} ({system.SampleRate} Hz)"));
        return new RecordingSession(folder, capture, metadata, null, levels) { micSource = mics[0], systemSource = system };
    }

    // the audio's length in frames: the combined track, or the longest one
    static long Length(RecordingFolder folder) =>
        folder.AudioPath("combined") is { } c ? WavJoiner.Frames(c)
        : Math.Max(WavJoiner.Frames(folder.AudioPath("mic")), WavJoiner.Frames(folder.AudioPath("system")));

    /// Joins a stopped part's tracks after the recording's and closes the part: the folder is
    /// then one recording again, longer. Also what recovers a part a crash interrupted.
    public static void FinishPart(RecordingFolder folder, RecordingMetadata metadata, string partDir, IReadOnlyDictionary<string, string> partFiles, DateTime stoppedAt)
    {
        WavJoiner.DeleteLeftovers(folder.Directory);
        var before = (long)Math.Round(metadata.Parts[^1].Offset * AudioFile.SpeechRate);
        var added = partFiles.TryGetValue("combined", out var pc) ? WavJoiner.Frames(pc) : partFiles.Values.Select(WavJoiner.Frames).DefaultIfEmpty(0).Max();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var joins = new List<(IReadOnlyList<(string? Path, long Frames)>, string)>();
        foreach (var (track, file) in new[] { ("mic", RecordingCapture.MicFile), ("system", RecordingCapture.SystemFile), ("combined", RecordingCapture.CombinedFile) })
        {
            var main = folder.AudioPath(track);
            var part = partFiles.GetValueOrDefault(track);
            if (main is null && part is null) continue;
            var dest = main ?? folder.PathOf(file);
            joins.Add(([(main, before), (part, added)], dest));
            files[track] = dest;
        }
        // all tracks or none: if this fails the recording is as it was, and the part's audio is
        // still in its folder (the part stays open, and joins at the next start of the Host)
        WavJoiner.JoinAll(joins);
        metadata.EndPart(stoppedAt, added / (double)AudioFile.SpeechRate, files);
        folder.WriteMetadata(metadata);
        TryDelete(partDir);
    }

    public void SetMicMuted(bool muted) => capture.SetMicMuted(muted);
    public void SetMicGain(float gain) => capture.SetMicGain(gain);

    /// Stops and mixes. Returns false (and deletes the folder) when the recording is shorter
    /// than minSeconds, as the Python app discards short recordings.
    public async Task<bool> StopAsync(int minSeconds)
    {
        await levelTimer.DisposeAsync();
        var files = await capture.StopAsync();
        var duration = (DateTime.UtcNow - StartedUtc).TotalSeconds;
        if (partDirectory is not null)
        {
            if ((minSeconds > 0 && duration < minSeconds) || files.Count == 0)
            {
                TryDelete(partDirectory); // too short to keep: the recording stays as it was
                metadata.DropPart();
                Folder.WriteMetadata(metadata);
                return false;
            }
            await Task.Run(() => FinishPart(Folder, metadata, partDirectory, files, DateTime.Now));
            HostLog.Write($"recording continued and stopped: {Folder.Name}, part {metadata.Parts.Count} {duration:0} s, {metadata.Duration:0} s in all");
            return true;
        }
        if (minSeconds > 0 && duration < minSeconds)
        {
            TryDelete(Folder.Directory);
            return false;
        }
        metadata.Stop(DateTime.Now, duration, files);
        Folder.WriteMetadata(metadata);
        HostLog.Write($"recording stopped: {Folder.Name}, {duration:0} s; " + string.Join(", ", files.Select(f => $"{f.Key} {new FileInfo(f.Value).Length / 1024} KB")));
        return true;
    }

    internal static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await levelTimer.DisposeAsync();
        await capture.DisposeAsync();
    }
}
