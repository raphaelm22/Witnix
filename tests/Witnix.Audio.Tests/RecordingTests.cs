namespace Witnix.Audio.Tests;

public class StreamingResamplerTests
{
    [Theory]
    [InlineData(48000, 16000)]
    [InlineData(44100, 16000)]
    [InlineData(16000, 16000)]
    public void Chunked_output_equals_the_whole_buffer_output(int from, int to)
    {
        var rng = new Random(1);
        var input = Enumerable.Range(0, from * 2).Select(i => (float)(Math.Sin(i * 0.01) * 0.5 + rng.NextDouble() * 0.01)).ToArray();
        var whole = Resampler.Resample(input, from, to);

        var r = new StreamingResampler(from, to);
        var chunked = new List<float>();
        for (var i = 0; i < input.Length;)
        {
            var n = Math.Min(rng.Next(37, 2000), input.Length - i); // odd chunk sizes, as devices deliver
            chunked.AddRange(r.Process(input.AsSpan(i, n)));
            i += n;
        }
        chunked.AddRange(r.Flush());

        Assert.InRange(chunked.Count, whole.Length - 1, whole.Length + 1);
        // away from the very end (where the whole-buffer version sees the end of the signal)
        for (var i = 0; i < whole.Length - 100; i++) Assert.Equal(whole[i], chunked[i], 4);
    }
}

public class ChunkWriterTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-writer-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public async Task Leading_silence_is_written_before_held_audio()
    {
        var path = Path.Combine(dir, "mic.wav");
        var w = new ChunkWriter(path, 16000, held: true);
        w.Put([0.5f, 0.5f]);
        w.Release(leadingSilenceFrames: 3);
        await w.DisposeAsync();
        var (samples, rate) = AudioFile.ReadWav(path);
        Assert.Equal(16000, rate);
        Assert.Equal([0f, 0f, 0f, 0.5f, 0.5f], samples.Select(x => MathF.Round(x, 3)));
    }

    [Fact]
    public async Task A_track_that_got_nothing_leaves_no_file()
    {
        var path = Path.Combine(dir, "system.wav");
        await new ChunkWriter(path, 16000).DisposeAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task The_file_is_a_valid_wav_while_it_grows()
    {
        var path = Path.Combine(dir, "growing.wav");
        await using var w = new ChunkWriter(path, 16000);
        w.Put(new float[16000]);
        await Task.Delay(ChunkWriter.FlushInterval + TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        w.Put(new float[100]); // wakes the writer so it notices the interval passed
        // the header catches up within a moment (allow for a loaded machine)
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var frames = 0;
        while (DateTime.UtcNow < deadline && (frames = AudioFile.ReadWav(path).Samples.Length) < 16000)
            await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(frames >= 16000);
    }
}

public class RecordingCaptureTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("recording_").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    sealed class FakeSource(string name, int rate, float level) : ICaptureSource
    {
        public string Name => name;
        public int SampleRate => rate;
        public event Action<float[]>? Samples;
        public bool Stopped { get; private set; }
        public void Start() { }
        public void Push(int frames) => Samples?.Invoke(Enumerable.Repeat(level, frames).ToArray());
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    [Fact]
    public async Task Stop_writes_each_track_and_a_normalized_combined_mix()
    {
        var system = new FakeSource("speakers", 48000, 0.2f);
        var mic = new FakeSource("mic", 16000, 0.4f);
        var capture = new RecordingCapture(dir);
        capture.Start(system, [mic]);
        system.Push(48000);
        mic.Push(16000);

        var files = await capture.StopAsync();

        Assert.True(system.Stopped && mic.Stopped);
        Assert.Equal(["combined", "mic", "system"], files.Keys.Order());
        var combined = AudioFile.ReadWav(files["combined"]).Samples;
        Assert.Equal(0.95f, combined.Max(MathF.Abs), 2); // peak-normalized to 0.95
    }

    [Fact]
    public async Task Two_microphones_mix_into_mic_audio_and_the_raw_files_go()
    {
        var a = new FakeSource("a", 16000, 0.3f);
        var b = new FakeSource("b", 16000, 0.3f);
        var capture = new RecordingCapture(dir);
        capture.Start(null, [a, b]);
        a.Push(8000);
        b.Push(8000);

        var files = await capture.StopAsync();

        Assert.True(File.Exists(Path.Combine(dir, RecordingCapture.MicFile)));
        Assert.False(File.Exists(Path.Combine(dir, RecordingCapture.Mic1RawFile)));
        Assert.False(File.Exists(Path.Combine(dir, RecordingCapture.Mic2RawFile)));
        Assert.Equal(0.3f, AudioFile.ReadWav(files["mic"]).Samples[100], 2); // not clipping: not normalized
    }

    [Fact]
    public async Task Mute_wins_over_gain_and_never_touches_system_audio()
    {
        var system = new FakeSource("speakers", 16000, 0.2f);
        var mic = new FakeSource("mic", 16000, 0.4f);
        var capture = new RecordingCapture(dir);
        capture.Start(system, [mic]);
        capture.SetMicGain(2);
        capture.SetMicMuted(true);
        system.Push(1600);
        mic.Push(1600);

        var files = await capture.StopAsync();

        Assert.All(AudioFile.ReadWav(files["mic"]).Samples, x => Assert.Equal(0f, x));
        Assert.Equal(0.2f, AudioFile.ReadWav(files["system"]).Samples[500], 2);
    }

    [Fact]
    public async Task What_arrives_while_paused_is_left_out_of_every_track()
    {
        var system = new FakeSource("speakers", 16000, 0.2f);
        var mic = new FakeSource("mic", 16000, 0.4f);
        var capture = new RecordingCapture(dir);
        capture.Start(system, [mic]);
        var levels = new List<float>();
        capture.Level += l => levels.Add(l.Peak);
        system.Push(1600);
        mic.Push(1600);
        capture.SetPaused(true);
        system.Push(8000);
        mic.Push(8000);
        Assert.All(levels.Skip(2), x => Assert.Equal(0f, x)); // the meters show nothing while paused
        capture.SetPaused(false);
        system.Push(1600);
        mic.Push(1600);

        var files = await capture.StopAsync();

        Assert.InRange(AudioFile.ReadWav(files["system"]).Samples.Length, 3190, 3210);
        Assert.InRange(AudioFile.ReadWav(files["mic"]).Samples.Length, 3190, 3200 + 1600); // plus the silence that aligns its start
    }
}

public class WavJoinerTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("join_").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    async Task<string> Tone(string name, int frames, float level)
    {
        var path = Path.Combine(dir, name);
        await using (var w = new ChunkWriter(path, AudioFile.SpeechRate)) w.Put(Enumerable.Repeat(level, frames).ToArray());
        return path;
    }

    [Fact]
    public async Task Parts_go_back_to_back_and_a_missing_track_is_silence_of_its_length()
    {
        var first = await Tone("mic_audio.wav", 16000, 0.5f);
        var second = await Tone("part.wav", 8000, -0.25f);

        WavJoiner.Join([(first, 16000), (null, 4000), (second, 8000)], first); // in place, as at Stop

        var (samples, rate) = AudioFile.ReadWav(first);
        Assert.Equal(16000, rate);
        Assert.Equal(28000, samples.Length);
        Assert.Equal(28000, WavJoiner.Frames(first));
        Assert.Equal(0.5f, samples[15999], 3);
        Assert.Equal(0f, samples[18000]);
        Assert.Equal(-0.25f, samples[27999], 3);
        Assert.False(File.Exists(first + ".tmp"));
    }

    [Fact]
    public async Task A_file_the_player_has_open_is_still_replaced_and_the_player_keeps_its_old_audio()
    {
        var first = await Tone("combined_audio.wav", 16000, 0.5f);
        var second = await Tone("part.wav", 8000, -0.25f);
        using var player = new AudioReader(first); // the app's player keeps the file open after playing it

        WavJoiner.Join([(first, 16000), (second, 8000)], first);

        Assert.Equal(24000, WavJoiner.Frames(first));
        Assert.Equal(-0.25f, AudioFile.ReadWav(first).Samples[23999], 3);
        Assert.Equal(16000, player.Frames); // what it had open is the old file
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Leftovers_of_an_earlier_join_are_removed_and_the_audio_is_not()
    {
        File.WriteAllText(Path.Combine(dir, "combined_audio.wav"), "keep");
        File.WriteAllText(Path.Combine(dir, "combined_audio.wav.1a2b3c4d.old"), "x");
        File.WriteAllText(Path.Combine(dir, "mic_audio.wav.tmp"), "x");
        File.WriteAllText(Path.Combine(dir, "metadata.json"), "keep");

        WavJoiner.DeleteLeftovers(dir);

        Assert.Equal(["combined_audio.wav", "metadata.json"], Directory.GetFiles(dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Tracks_are_joined_all_or_none()
    {
        var mic = await Tone("mic_audio.wav", 16000, 0.5f);
        var combined = await Tone("combined_audio.wav", 16000, 0.5f);
        var part = await Tone("part.wav", 8000, -0.25f);
        var bad = Path.Combine(dir, "bad.wav");
        File.WriteAllText(bad, new string('x', 5000)); // not a WAV

        Assert.ThrowsAny<Exception>(() => WavJoiner.JoinAll([
            ([(mic, 16000), (part, 8000)], mic),
            ([(combined, 16000), (bad, 8000)], combined)]));

        Assert.Equal(16000, WavJoiner.Frames(mic)); // the first track was not left longer than the second
        Assert.Equal(16000, WavJoiner.Frames(combined));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public async Task A_file_longer_than_its_part_is_cut_and_a_shorter_one_padded()
    {
        var a = await Tone("a.wav", 1000, 0.5f);
        var b = await Tone("b.wav", 1000, 0.5f);
        var dest = Path.Combine(dir, "out.wav");

        WavJoiner.Join([(a, 600), (b, 1500)], dest);

        var samples = AudioFile.ReadWav(dest).Samples;
        Assert.Equal(2100, samples.Length);
        Assert.Equal(0.5f, samples[599], 3);
        Assert.Equal(0.5f, samples[1599], 3);
        Assert.Equal(0f, samples[1600]);
    }
}
