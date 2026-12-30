using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using static Witnix.Host.Tests.WorkerLossTests;

namespace Witnix.Host.Tests;

/// Which engine a job runs with, what it leaves in the recording and what the user is told.
public sealed class TranscriptionEngineJobTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-engine-job-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    HostCore Core(TranscriptionEngine engine = TranscriptionEngine.Auto, string? language = "pt", string model = "small.en")
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            Diarization = { Enabled = false },
            Transcription = { Engine = engine, Language = language, Model = model },
        });
        return core;
    }

    RecordingFolder Recording(string name = "recording_20261230_100000")
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        var metadata = rec.LoadMetadata()!;
        metadata.Stop(DateTime.Now, 60, new Dictionary<string, string>());
        rec.WriteMetadata(metadata);
        File.WriteAllText(rec.PathOf("combined_audio.wav"), "");
        return rec;
    }

    static ModelsStatus Status(TranscriptionEngine engine, string? unavailable = null) =>
        new([new("whisper", true, 1, false), new("vad", true, 1, false)], engine, unavailable);

    static async Task Until(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "the job did not end");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    async Task<JobProblem?> RunQueued(HostCore core, Script script)
    {
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        _ = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);
        return core.State.JobProblem;
    }

    [Fact]
    public async Task The_engine_the_worker_resolves_is_used_and_recorded()
    {
        var core = Core();
        var rec = Recording();
        var script = new Script { Status = _ => Status(TranscriptionEngine.Light) };
        core.Queue.Enqueue(rec.Directory);

        var problem = await RunQueued(core, script);

        Assert.Null(problem);
        Assert.Equal((TranscriptionEngine.Auto, "pt"), script.Asked[0]);
        // the language as chosen: an English-only Whisper model says nothing about the light engine
        Assert.Equal((TranscriptionEngine.Light, "pt"), (script.Jobs[0].Engine, script.Jobs[0].Language));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
        Assert.Equal("pt", rec.ReadTranscript()!.Language);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_light_engine_that_cannot_be_used_keeps_the_text_and_says_so(bool knownBefore)
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var script = knownBefore
            ? new Script { Status = _ => Status(TranscriptionEngine.Whisper, "blocked") }
            : new Script { Result = r => r with { Engine = TranscriptionEngine.Whisper, LightFailed = "blocked" } };
        core.Queue.Enqueue(rec.Directory);

        var problem = await RunQueued(core, script);

        Assert.Equal((JobErrors.LightEngine, "blocked"), (problem?.Code, problem?.Detail));
        Assert.Equal("job", Assert.Single(rec.ReadTranscript()!.Segments).Text);
        Assert.Equal("whisper", (string?)rec.LoadMetadata()!.Node["transcribed_with"]);
    }

    [Fact]
    public async Task Asked_for_the_best_quality_Whisper_does_the_whole_recording_and_the_request_is_gone()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribedWith = TranscriptionEngine.Light;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        var script = new Script();
        core.Enqueue(rec.Directory, bestQuality: true);
        Assert.True(rec.LoadMetadata()!.BestQuality); // kept until the text is there

        await RunQueued(core, script);

        Assert.Equal((TranscriptionEngine.Whisper, 0d), (script.Jobs[0].Engine, script.Jobs[0].OffsetSeconds));
        var after = rec.LoadMetadata()!;
        Assert.False(after.BestQuality);
        Assert.Null(after.TranscribeFrom);
        Assert.Equal(TranscriptionEngine.Whisper, after.TranscribedWith);
    }

    [Fact]
    public async Task Asking_again_without_it_drops_the_request_for_the_best_quality()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        core.Enqueue(rec.Directory, bestQuality: true);
        core.Enqueue(rec.Directory, bestQuality: false);
        var script = new Script();

        await RunQueued(core, script);

        Assert.Equal(TranscriptionEngine.Light, script.Jobs[0].Engine);
    }

    [Fact]
    public async Task A_new_part_leaves_a_text_partly_light_marked_as_light()
    {
        var core = Core(TranscriptionEngine.Whisper);
        var rec = Recording();
        var text = Transcript.Create("pt", 30);
        text.Add(0, 1, "before");
        rec.SaveTranscript(text);
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribedWith = TranscriptionEngine.Light;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        core.Queue.Enqueue(rec.Directory);

        await RunQueued(core, new Script());

        Assert.Equal(["before", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
    }

    [Fact]
    public async Task The_second_attempt_on_the_CPU_keeps_the_engine()
    {
        var core = Core();
        var script = new Script
        {
            Status = e => Status(e == TranscriptionEngine.Auto ? TranscriptionEngine.Light : e),
            Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask,
        };
        core.Queue.Enqueue(Recording().Directory);

        await RunQueued(core, script);

        Assert.Equal([TranscriptionEngine.Light, TranscriptionEngine.Light], script.Jobs.Select(j => j.Engine));
        Assert.Equal(Device.Cpu, script.Jobs[1].Device);
    }

    [Fact]
    public async Task A_worker_lost_before_the_engine_was_known_does_not_turn_automatic_into_light()
    {
        var core = Core();
        var script = new Script { StatusFails = call => call == 1 ? new ConnectionLostException() : null };
        core.Queue.Enqueue(Recording().Directory);

        await RunQueued(core, script);

        Assert.Equal(TranscriptionEngine.Whisper, Assert.Single(script.Jobs).Engine);
    }

    [Fact]
    public async Task Live_transcription_keeps_the_language_it_detected()
    {
        var script = new Script { Status = _ => Status(TranscriptionEngine.Light), Detected = "es" };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var dir = Recording().Directory;
        var live = new LiveTranscription(dir, dir, 0, ct => worker.AcquireAsync(ct), null, Device.Auto,
            poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Auto);

        await Until(() => live.Result.DoneUntil >= 3 * 16000);
        live.Stop();
        await live.Running;

        Assert.Equal((TranscriptionEngine.Auto, (string?)null), script.Asked[0]);
        Assert.Equal((TranscriptionEngine.Light, null), (script.Live[0].Engine, script.Live[0].Language));
        Assert.Equal((TranscriptionEngine.Light, "es"), (script.Live[1].Engine, script.Live[1].Language));
        Assert.True(live.Light);
    }

    [Fact]
    public void A_new_install_starts_on_automatic_and_an_updated_one_keeps_Whisper()
    {
        var paths = new AppPaths(home);
        Assert.Equal(TranscriptionEngine.Auto, new HostCore(paths, new MemorySecrets(), exit).Settings.Transcription.Engine);

        File.WriteAllText(paths.Settings, """{"transcription": {"model": "small"}}""");
        Assert.Equal(TranscriptionEngine.Whisper, new HostCore(paths, new MemorySecrets(), exit).Settings.Transcription.Engine);
    }

    [Theory]
    [InlineData("CPU,GPU:Intel Arc,CUDA:RTX 4070", "RTX 4070")]
    [InlineData("CPU,NPU,GPU:Intel Arc", "Intel Arc")]
    [InlineData("CPU,METAL:Apple M3", "Apple M3")]
    [InlineData("CPU,NPU", null)]
    public void The_usable_GPU_is_the_one_Whisper_would_take(string devices, string? expected) =>
        Assert.Equal(expected, ModelsAndDiagnostics.UsableGpu(devices.Split(',')));
}
