using Witnix.Audio;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Stopping a continued recording while something (the app's player) has its audio open.
public sealed class ContinueRecordingTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-continue-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    static async Task Tone(string path, int frames, float level)
    {
        await using var w = new ChunkWriter(path, AudioFile.SpeechRate);
        w.Put(Enumerable.Repeat(level, frames).ToArray());
    }

    /// A stopped recording of 1 s, and a continued part of 0.5 s waiting in part_2.
    async Task<(RecordingFolder Rec, string Part, Dictionary<string, string> PartFiles)> ContinuedAsync()
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261209_100000")).FullName);
        var combined = rec.PathOf(RecordingCapture.CombinedFile);
        await Tone(combined, 16000, 0.5f);
        var started = new DateTime(2026, 12, 9, 10, 0, 0);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddSeconds(1), 1, new Dictionary<string, string> { ["combined"] = combined });
        rec.WriteMetadata(meta);

        meta.BeginPart(started.AddMinutes(30), 1);
        rec.WriteMetadata(meta);
        var part = Directory.CreateDirectory(RecordingSession.PartDirectory(rec, 2)).FullName;
        await Tone(Path.Combine(part, RecordingCapture.MicFile), 8000, -0.25f);
        return (rec, part, new() { ["mic"] = Path.Combine(part, RecordingCapture.MicFile) });
    }

    [Fact]
    public async Task A_part_is_joined_while_the_player_has_the_recordings_audio_open()
    {
        var (rec, part, files) = await ContinuedAsync();
        var combined = rec.PathOf(RecordingCapture.CombinedFile);
        using var player = new AudioReader(combined);

        RecordingSession.FinishPart(rec, part, files, new DateTime(2026, 12, 9, 10, 30, 1));

        Assert.Equal(24000, WavJoiner.Frames(combined));
        Assert.Equal(16000, player.Frames);
        var read = rec.ReadMetadata()!;
        Assert.False(read.IsOpen);
        Assert.Equal(1.5, read.Duration!.Value, 3);
        Assert.False(Directory.Exists(part));
    }

    [Fact]
    public async Task A_part_that_cannot_be_joined_stays_pending_and_joins_when_the_audio_is_free()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var (rec, part, files) = await ContinuedAsync();
        var combined = rec.PathOf(RecordingCapture.CombinedFile);
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        var settings = new AppSettings { Output = { Directory = Path.Combine(home, "recordings") } };
        core.SaveSettings(settings);

        // open without sharing delete: not even a rename is allowed
        var holder = new FileStream(combined, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Assert.ThrowsAny<IOException>(() => RecordingSession.FinishPart(rec, part, files, DateTime.Now));
            Assert.Equal(16000, WavJoiner.Frames(combined)); // as it was
            Assert.True(File.Exists(files["mic"])); // the part's audio is safe
            Assert.True(rec.ReadMetadata()!.IsContinuing);
            Assert.False(await core.TryJoinPendingPartAsync(rec.Directory));
        }
        finally
        {
            holder.Dispose();
        }

        Assert.True(await core.TryJoinPendingPartAsync(rec.Directory));
        Assert.Equal(24000, WavJoiner.Frames(combined));
        Assert.False(rec.ReadMetadata()!.IsOpen);
    }
}
