using Witnix.Audio;

namespace Witnix.Host.Tests;

/// Real devices: the default microphone and the default output's loopback. Local only, since CI
/// machines have no audio endpoints: set WITNIX_AUDIO_SMOKE=1.
public class CaptureSmokeTests
{
    [Fact]
    public async Task Default_devices_record_aligned_tracks_even_when_nothing_plays()
    {
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var dir = Directory.CreateTempSubdirectory("recording_").FullName;
        try
        {
            var capture = new RecordingCapture(dir);
            capture.Start(new Native.LoopbackSource(null), [new Native.MicrophoneSource(null)]);
            await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
            var files = await capture.StopAsync();

            var lengths = files.ToDictionary(f => f.Key, f => AudioFile.ReadWav(f.Value).Samples.Length / 16000.0);
            foreach (var (track, seconds) in lengths) TestContext.Current.TestOutputHelper?.WriteLine($"{track}: {seconds:F2}s");
            // loopback delivers nothing while silent; the gaps must still be filled, so the tracks
            // cover the recording and stay within a fraction of a second of each other
            Assert.All(lengths.Values, s => Assert.InRange(s, 3.5, 5.5));
            Assert.True(Math.Abs(lengths["mic"] - lengths["system"]) < 0.5, "mic and system tracks aligned");
            Assert.Contains("system", files.Keys);
            Assert.Contains("mic", files.Keys);
            Assert.Contains("combined", files.Keys);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task The_audio_test_opens_both_default_devices()
    {
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var r = await HostCore.TestAudioAsync(null, null, TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine($"{r}");
        Assert.Null(r.MicError);
        Assert.Null(r.SystemError);
        Assert.InRange(r.MicPeak, 0, 1);
    }

    [Fact]
    public void The_microphone_privacy_store_is_readable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS lists only the apps using the microphone now");
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var entries = Native.MicUsageReader.Read();
        var apps = Witnix.Core.Meetings.MeetingApps.UsingMicrophone(entries);
        TestContext.Current.TestOutputHelper?.WriteLine($"{entries.Count} entries; meeting apps on the mic now: {string.Join(", ", apps)}; known meeting apps seen: {string.Join(", ", entries.Select(e => Witnix.Core.Meetings.MeetingApps.Name(e.KeyName, e.Packaged)).OfType<string>().Distinct())}");
        Assert.NotEmpty(entries);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]
    public async Task Per_app_capture_records_what_this_process_plays()
    {
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("recording_").FullName;
        try
        {
            var capture = new RecordingCapture(dir);
            capture.Start(new Native.ProcessLoopbackSource([Environment.ProcessId], "test"), []);
            // play 2 s of a 440 Hz tone from this very process
            var tone = Enumerable.Range(0, 48000 * 2).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / 48000))).ToArray();
            var path = Path.Combine(dir, "tone.wav");
            await using (var w = new ChunkWriter(path, 48000)) w.Put(tone);
            using (var player = new Native.RecordingPlayer())
            {
                player.Play(path, 0);
                await Task.Delay(2500, ct);
            }
            var files = await capture.StopAsync();
            var system = AudioFile.ReadWav(files["system"]).Samples;
            var rms = Math.Sqrt(system.Average(x => x * (double)x));
            TestContext.Current.TestOutputHelper?.WriteLine($"system track {system.Length / 16000.0:F2}s, rms {rms:F3}");
            Assert.True(rms > 0.05, "the tone should be in the per-app track");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Apps_that_play_audio_are_listed()
    {
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var apps = Native.AudioApps.List();
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join("; ", apps.Select(a => $"{a.Name} [{a.ProcessIds.Count} pid] {(a.Active ? "active" : "")}")));
        Assert.All(apps, a => Assert.NotEmpty(a.ProcessIds));
    }

    /// Playback on the default output (silence) that starts right at, or just before, the end.
    [Theory]
    [InlineData(0)]
    [InlineData(0.02)]
    [InlineData(0.1)]
    [InlineData(0.5)]
    public async Task Playback_started_near_the_end_still_ends(double left)
    {
        if (Environment.GetEnvironmentVariable("WITNIX_AUDIO_SMOKE") != "1") Assert.Skip("set WITNIX_AUDIO_SMOKE=1");
        var path = Path.Combine(Directory.CreateTempSubdirectory("tt-play-").FullName, "a.wav");
        try
        {
            await using (var w = new ChunkWriter(path, 16000)) w.Put(new float[16000 * 2]);
            using var player = new Native.RecordingPlayer();
            using var ended = new ManualResetEventSlim();
            player.Ended += ended.Set;
            player.Play(path, 2 - left);
            Assert.True(ended.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
