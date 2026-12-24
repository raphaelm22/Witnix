using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// What the Host does at start with the recordings a crash left without an end.
[Collection("HostLog")]
public sealed class RecoveryTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-recover-").FullName;
    readonly CancellationTokenSource exit = new();
    string Recordings => Path.Combine(home, "recordings");

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    HostCore Core()
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings { Output = { Directory = Recordings }, General = { AutoTranscribe = false } });
        return core;
    }

    RecordingFolder Open(string name)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Recordings, name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        return rec;
    }

    static async Task Tone(string path, float level, int frames = 16000)
    {
        await using var w = new ChunkWriter(path, AudioFile.SpeechRate);
        w.Put(Enumerable.Repeat(level, frames).ToArray());
    }

    static float Peak(string path) => AudioFile.ReadWav(path).Samples.Max(MathF.Abs);

    [Fact]
    public async Task A_damaged_recording_does_not_stop_the_others_from_being_recovered()
    {
        var core = Core();
        var bad = Open("recording_20261224_100000");
        File.WriteAllBytes(bad.PathOf(RecordingCapture.MicFile), []);
        var good = Open("recording_20261224_110000");
        await Tone(good.PathOf(RecordingCapture.MicFile), 0.3f);

        await core.RecoverAsync();

        Assert.False(good.ReadMetadata()!.IsOpen);
        Assert.False(bad.ReadMetadata()!.IsOpen); // closed, without audio
        Assert.True(File.Exists(bad.PathOf(RecordingCapture.MicFile)));
    }

    [Fact]
    public async Task A_damaged_track_is_left_out_and_kept_on_disk()
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        File.WriteAllText(rec.PathOf(RecordingCapture.SystemFile), "not audio");
        await Tone(rec.PathOf(RecordingCapture.MicFile), 0.3f);

        await core.RecoverAsync();

        var meta = rec.ReadMetadata()!;
        Assert.False(meta.IsOpen);
        Assert.Equal(1, meta.Duration!.Value, 3);
        Assert.True(Peak(rec.PathOf(RecordingCapture.CombinedFile)) > 0.2);
        Assert.Equal("not audio", File.ReadAllText(rec.PathOf(RecordingCapture.SystemFile)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_microphones_are_recovered(bool withSystem)
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        await Tone(rec.PathOf(RecordingCapture.Mic1RawFile), 0.3f);
        await Tone(rec.PathOf(RecordingCapture.Mic2RawFile), 0.3f);
        if (withSystem) await Tone(rec.PathOf(RecordingCapture.SystemFile), 0);

        await core.RecoverAsync();

        Assert.Equal(1, rec.ReadMetadata()!.Duration!.Value, 3);
        Assert.True(Peak(rec.PathOf(RecordingCapture.CombinedFile)) > 0.2);
        Assert.True(File.Exists(rec.PathOf(RecordingCapture.MicFile)));
        Assert.False(File.Exists(rec.PathOf(RecordingCapture.Mic1RawFile)));
        Assert.False(File.Exists(rec.PathOf(RecordingCapture.Mic2RawFile)));
    }

    [Fact]
    public async Task One_raw_microphone_left_alone_is_the_microphone_track()
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        await Tone(rec.PathOf(RecordingCapture.Mic2RawFile), 0.3f);

        await core.RecoverAsync();

        Assert.True(Peak(rec.PathOf(RecordingCapture.MicFile)) > 0.2);
        Assert.False(File.Exists(rec.PathOf(RecordingCapture.Mic2RawFile)));
    }

    [Fact]
    public async Task A_lone_microphone_is_renamed_and_never_copied_then_deleted()
    {
        // a copy still in memory at a power cut, with the original already gone, loses the microphone
        var rec = Open("recording_20261224_100000");
        await Tone(rec.PathOf(RecordingCapture.Mic2RawFile), 0.3f);
        using (var same = new FileStream(rec.PathOf(RecordingCapture.Mic2RawFile), FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            RecordingCapture.FinishTracks(rec.Directory);
            same.Seek(0, SeekOrigin.End);
            same.Write([1, 2]); // goes where the file went
        }

        Assert.Equal(44 + 16000 * 2 + 2, new FileInfo(rec.PathOf(RecordingCapture.MicFile)).Length);
    }

    [Fact]
    public async Task Microphones_already_mixed_are_not_added_again()
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        // the crash came after mic_audio.wav was made and before the raw tracks went
        await Tone(rec.PathOf(RecordingCapture.MicFile), 0.3f);
        await Tone(rec.PathOf(RecordingCapture.Mic2RawFile), 0.9f);

        await core.RecoverAsync();

        Assert.Equal(0.3f, Peak(rec.PathOf(RecordingCapture.MicFile)), 2);
        Assert.False(File.Exists(rec.PathOf(RecordingCapture.Mic2RawFile)));
    }

    [Fact]
    public async Task A_continued_part_with_two_microphones_is_joined_with_both()
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        var combined = rec.PathOf(RecordingCapture.CombinedFile);
        await Tone(combined, 0);
        var meta = rec.ReadMetadata()!;
        meta.Stop(DateTime.Now, 1, new Dictionary<string, string> { ["combined"] = combined });
        meta.BeginPart(DateTime.Now, 1);
        rec.WriteMetadata(meta);
        var part = Directory.CreateDirectory(RecordingSession.PartDirectory(rec, 2)).FullName;
        await Tone(Path.Combine(part, RecordingCapture.Mic1RawFile), 0.3f);
        await Tone(Path.Combine(part, RecordingCapture.Mic2RawFile), 0.3f);
        File.WriteAllBytes(Path.Combine(part, RecordingCapture.SystemFile), []);

        await core.RecoverAsync();

        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.Equal(32000, WavJoiner.Frames(combined));
        Assert.True(Peak(combined) > 0.2);
        Assert.Single(Directory.GetFiles(rec.Directory, "part_2_" + RecordingCapture.SystemFile)); // the unreadable one
    }

    [Fact]
    public async Task A_recording_that_cannot_be_mixed_now_stays_open_for_the_next_start()
    {
        var core = Core();
        var stuck = Open("recording_20261224_100000");
        await Tone(stuck.PathOf(RecordingCapture.MicFile), 0.3f);
        Directory.CreateDirectory(stuck.PathOf(RecordingCapture.CombinedFile)); // the mix cannot be written there
        var good = Open("recording_20261224_110000");
        await Tone(good.PathOf(RecordingCapture.MicFile), 0.3f);

        await core.RecoverAsync();

        Assert.True(stuck.ReadMetadata()!.IsOpen);
        Assert.False(good.ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task The_host_does_not_wait_for_the_mixing_to_go_on()
    {
        var ct = TestContext.Current.CancellationToken;
        var core = Core();
        var rec = Open("recording_20261224_100000");
        await Tone(rec.PathOf(RecordingCapture.MicFile), 0.3f);
        using var held = new ManualResetEventSlim();
        core.Recovering = _ => held.Wait(ct);

        var recovery = core.RecoverAsync();
        var later = Open("recording_20261224_110000"); // started after the listing
        Assert.False(recovery.IsCompleted);
        held.Set();
        await recovery.WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.True(later.ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task A_listener_that_fails_does_not_stop_the_recovery()
    {
        var core = Core();
        var first = Open("recording_20261224_100000");
        var second = Open("recording_20261224_110000");
        core.RecordingChanged += (_, _) => throw new InvalidOperationException("boom");

        await core.RecoverAsync();

        Assert.False(first.ReadMetadata()!.IsOpen);
        Assert.False(second.ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task The_jobs_run_even_when_the_recovery_fails()
    {
        var ran = false;

        await HostCore.AfterRecoveryAsync(Task.FromException(new InvalidOperationException("boom")), () =>
        {
            ran = true;
            return Task.CompletedTask;
        });

        Assert.True(ran);
    }

    [Fact]
    public async Task A_missing_recordings_folder_is_logged()
    {
        var core = Core();
        var logs = Path.Combine(home, "logs");
        var text = "";
        // HostLog is one per process and other tests point it elsewhere
        for (var i = 0; i < 20 && !text.Contains("recordings folder", StringComparison.Ordinal); i++)
        {
            HostLog.Init(logs);
            await core.RecoverAsync();
            if (Directory.Exists(logs)) text = string.Concat(Directory.GetFiles(logs, "host-*.log").Select(File.ReadAllText));
        }

        Assert.Contains("recordings folder is missing", text);
    }

    [Fact]
    public async Task A_recording_deleted_before_its_turn_is_skipped()
    {
        var core = Core();
        var first = Open("recording_20261224_100000");
        var second = Open("recording_20261224_110000");
        var seen = new List<string>();
        core.Recovering = r =>
        {
            seen.Add(r.Name);
            var other = r.Name == first.Name ? second : first;
            Directory.Delete(other.Directory, recursive: true);
        };

        await core.RecoverAsync();

        Assert.Single(seen);
    }

    [Fact]
    public async Task Audio_past_what_a_tracks_header_says_is_recovered_too()
    {
        var core = Core();
        var rec = Open("recording_20261224_100000");
        foreach (var file in new[] { RecordingCapture.Mic1RawFile, RecordingCapture.Mic2RawFile })
        {
            await Tone(rec.PathOf(file), 0.3f);
            using var f = new FileStream(rec.PathOf(file), FileMode.Open);
            f.Position = 40;
            f.Write(BitConverter.GetBytes(16000)); // half a second: the crash came before the header's next update
        }

        await core.RecoverAsync();

        Assert.Equal(16000, AudioFile.ReadWav(rec.PathOf(RecordingCapture.CombinedFile)).Samples.Length);
        Assert.False(File.Exists(rec.PathOf(RecordingCapture.Mic1RawFile)));
    }
}
