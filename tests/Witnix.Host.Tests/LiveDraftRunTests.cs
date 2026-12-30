using Witnix.Contracts;
using Witnix.Core.Settings;
using static Witnix.Host.Tests.WorkerLossTests;

namespace Witnix.Host.Tests;

/// A live run of the light engine: its language, its download and its starting over.
public sealed class LiveDraftRunTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-draft-run-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static async Task Until(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "the live run did not get there");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    static ModelsStatus Light(bool present = true) =>
        new([new("light", present, 1, false), new("vad", true, 1, false)], TranscriptionEngine.Light);

    static Script Draft() => new() { Status = _ => Light() };

    LiveTranscription Run(WorkerSupervisor worker, string? language = null, LiveTranscription.Progress? resume = null,
        LiveTranscription.Fetch? fetch = null, List<LiveUpdate>? updates = null)
    {
        var run = new LiveTranscription(home, home, 0, ct => worker.AcquireAsync(ct), language, Device.Auto, resume,
            poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Light, guess: () => "es", fetch: fetch);
        if (updates is not null) run.Updated += u => { lock (updates) updates.Add(u); };
        return run;
    }

    static WorkerSupervisor Supervisor(Script script) => new("stand-in") { StandIn = () => new FakeWorker(script) };

    static async Task Stop(LiveTranscription run)
    {
        run.Stop();
        await run.Running;
    }

    [Fact]
    public async Task Detecting_starts_in_the_guess_and_checks_until_sure()
    {
        var script = Draft();
        script.LiveAnswer = r => r.LanguageChecks is { } done
            ? new([], r.DoneUntil, r.Peak, r.Language, done + 1, LanguageConfirmed: done == 1)
            : null;
        await using var worker = Supervisor(script);

        var run = Run(worker);
        await Until(() => script.Live.Count >= 4);
        await Stop(run);

        Assert.Equal([("es", (int?)0), ("es", 1), ("es", null), ("es", null)], script.Live.Take(4).Select(r => (r.Language!, r.LanguageChecks)));
        Assert.True(run.Draft);
        Assert.True(run.LanguageHolds(null));
    }

    [Fact]
    public async Task Another_language_starts_the_draft_over_from_the_beginning()
    {
        var script = Draft();
        script.LiveSeconds = 3;
        script.LiveAnswer = r => r.LanguageChecks is not null && r.DoneUntil == 2 * 16000
            ? new([], r.DoneUntil, r.Peak, "fr", 2, LanguageConfirmed: true)
            : r.DoneUntil < 3 * 16000
                ? new([new(r.DoneUntil / 16000, r.DoneUntil / 16000 + 1, r.Language!)], r.DoneUntil + 16000, r.Peak, r.Language, r.LanguageChecks ?? 2)
                : null;
        await using var worker = Supervisor(script);
        var updates = new List<LiveUpdate>();

        var run = Run(worker, updates: updates);
        await Until(() => run.Result.Segments.Count == 3 && run.Result.Segments[0].Text == "fr");
        await Stop(run);

        Assert.Equal(["fr", "fr", "fr"], run.Result.Segments.Select(s => s.Text));
        var over = Assert.Single(updates, u => u.StartsOver);
        Assert.Equal((0, 0), (over.From, over.Segments.Count));
        Assert.All(updates, u => Assert.True(u.Draft));
    }

    [Fact]
    public async Task A_language_nobody_is_sure_of_stays_with_the_light_engine_and_does_not_hold()
    {
        var script = Draft();
        await using var worker = Supervisor(script);

        var run = Run(worker);
        await Until(() => script.Live.Count >= 3);
        await Stop(run);

        Assert.All(script.Live, r => Assert.Equal(TranscriptionEngine.Light, r.Engine));
        Assert.False(run.LanguageHolds(null));
    }

    [Fact]
    public async Task With_every_check_made_none_is_asked_for_again()
    {
        var script = Draft();
        await using var worker = Supervisor(script);

        var run = Run(worker, resume: new LiveTranscription.Progress([], 16000, 0.5f, Language: "it", Checks: 6));
        await Until(() => script.Live.Count >= 1);
        await Stop(run);

        Assert.Null(script.Live[0].LanguageChecks);
        Assert.False(run.LanguageHolds(null));
    }

    [Fact]
    public async Task After_the_last_check_no_later_step_asks_for_one()
    {
        var script = Draft();
        // as the Worker answers: the count it was given, one more for a check made, 0 when it was given none
        script.LiveAnswer = r => new([], r.DoneUntil, r.Peak, r.Language, r.LanguageChecks is { } done ? done + 1 : 0);
        await using var worker = Supervisor(script);

        var run = Run(worker, resume: new LiveTranscription.Progress([], 16000, 0.5f, Language: "it", Checks: 5));
        await Until(() => script.Live.Count >= 4);
        await Stop(run);

        Assert.Equal([(int?)5, null, null, null], script.Live.Take(4).Select(r => r.LanguageChecks));
    }

    [Fact]
    public async Task Another_language_with_nothing_shown_yet_says_nothing_started_over()
    {
        var script = Draft();
        script.LiveAnswer = r => r.LanguageChecks is not null && r.DoneUntil == 2 * 16000
            ? new([], r.DoneUntil, r.Peak, "fr", 2, LanguageConfirmed: true)
            : new([], r.DoneUntil + 16000, r.Peak, r.Language, r.LanguageChecks ?? 2);
        await using var worker = Supervisor(script);
        var updates = new List<LiveUpdate>();

        var run = Run(worker, updates: updates);
        await Until(() => script.Live.Count >= 5);
        await Stop(run);

        Assert.Equal("fr", run.Language);
        Assert.Empty(updates);
    }

    [Fact]
    public async Task Turned_on_again_the_checks_go_on_from_where_they_were()
    {
        var script = Draft();
        await using var worker = Supervisor(script);

        var run = Run(worker, resume: new LiveTranscription.Progress([new(0, 1, "a")], 16000, 0.5f, Light: true, Language: "it", Checks: 3));
        await Until(() => script.Live.Count >= 1);
        await Stop(run);

        Assert.Equal(("it", 3, 16000L), (script.Live[0].Language, script.Live[0].LanguageChecks, script.Live[0].DoneUntil));
    }

    [Fact]
    public async Task A_language_chosen_that_is_not_the_drafts_starts_it_over()
    {
        var script = Draft();
        await using var worker = Supervisor(script);
        var updates = new List<LiveUpdate>();

        var run = Run(worker, "pt", new LiveTranscription.Progress([new(0, 1, "a")], 16000, 0.5f, Light: true, Language: "it"), updates: updates);
        await Until(() => script.Live.Count >= 1);
        await Stop(run);

        Assert.Equal(("pt", (int?)null, 0L), (script.Live[0].Language, script.Live[0].LanguageChecks, script.Live[0].DoneUntil));
        Assert.True(updates[0].StartsOver);
        Assert.True(run.LanguageHolds("pt"));
        Assert.False(run.LanguageHolds("en"));
    }

    [Fact]
    public async Task A_model_that_is_missing_is_fetched_before_the_first_step()
    {
        var there = false;
        var script = new Script { Status = _ => Light(there) };
        await using var worker = Supervisor(script);
        var seen = new List<WorkerProgress?>();
        LiveTranscription? run = null;
        var gate = new TaskCompletionSource();

        run = Run(worker, fetch: async (_, _, _, language, report, ct) =>
        {
            Assert.Null(language); // detecting: every pack and the detector
            Assert.Empty(script.Live);
            report(new WorkerProgress(WorkerStage.Download, 1, 2, "TinyASR"));
            await gate.Task.WaitAsync(ct);
            there = true;
        });
        await Until(() => run.Download is { Done: 1, Total: 2 });
        gate.SetResult();
        await Until(() => script.Live.Count >= 1);

        Assert.Null(run.Download);
        await Stop(run);
    }

    [Fact]
    public async Task A_download_that_fails_ends_the_run_with_the_reason()
    {
        var script = new Script { Status = _ => Light(present: false) };
        await using var worker = Supervisor(script);

        var run = Run(worker, fetch: (_, _, _, _, _, _) => throw new InvalidDataException("no network"));
        await run.Running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("no network", run.Failed?.Message);
        Assert.Null(run.Download);
        Assert.Empty(script.Live);
    }
}
