using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Search;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Measures what a search holds, so nothing else runs meanwhile.
[CollectionDefinition(nameof(SemanticRankTests), DisableParallelization = true)]
public sealed class SemanticRankCollection;

/// Semantic search one recording at a time, without the Worker: the vectors are made up.
[Collection(nameof(SemanticRankTests))]
public sealed class SemanticRankTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-rank-").FullName;
    readonly CancellationTokenSource exit = new();
    static readonly float[] Query = [1, 0];

    public void Dispose()
    {
        exit.Cancel();
        Directory.Delete(home, recursive: true);
    }

    HostCore Core() => new(new AppPaths(home), new MemorySecrets(), exit);

    RecordingFolder Recording(int number, IReadOnlyList<(string Text, float Score)> segments, bool cached = true, int dimensions = 2)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", $"recording_20261224_{number:000000}")).FullName);
        var t = Transcript.Create("pt", segments.Count);
        for (var i = 0; i < segments.Count; i++) t.Add(i, i + 1, segments[i].Text, "SPEAKER_00");
        rec.WriteTranscript(t);
        if (cached) EmbeddingCache.Save(rec, "m", segments.DistinctBy(s => s.Text).ToDictionary(s => EmbeddingCache.Hash(s.Text), s => Vector(s.Score, dimensions)));
        return rec;
    }

    static float[] Vector(float score, int dimensions = 2)
    {
        var v = new float[dimensions];
        v[0] = score;
        return v;
    }

    static Task<IReadOnlyList<float[]>> Embed(List<string> texts) =>
        Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => Vector(0.9f)).ToList());

    [Fact]
    public async Task The_hits_and_their_order_are_those_of_ranking_the_whole_library()
    {
        var random = new Random(7);
        float[] scores = [0.1f, 0.3f, 0.5f, 0.7f, 0.9f]; // few values: many ties, some at the floor
        var recordings = Enumerable.Range(0, 11)
            .Select(r => Recording(r, Enumerable.Range(0, 9).Select(i => ($"{r}/{i}", scores[random.Next(scores.Length)])).ToList()))
            .ToList();
        var whole = TranscriptSearch.Semantic(recordings.SelectMany(rec =>
        {
            var cache = EmbeddingCache.Load(rec, "m");
            return rec.ReadTranscript()!.Segments.Select((s, i) => (rec.Directory, i, s.Start, s.Text, cache[EmbeddingCache.Hash(s.Text)]));
        }), Query);

        var hits = await Core().RankAsync(recordings.Select(r => r.Directory).ToList(), "m", Query, Embed, TestContext.Current.CancellationToken);

        Assert.Equal(TranscriptSearch.SemanticTop, hits.Count);
        Assert.Equal(whole, hits);
    }

    [Fact]
    public async Task An_unreadable_recording_is_passed_over_and_only_new_text_is_embedded()
    {
        var bad = Recording(1, [("a", 0.8f)]);
        File.WriteAllText(bad.PathOf(RecordingFolder.TranscriptFile), "[1, 2]");
        var new_ = Recording(2, [("b", 0f), ("c", 0f)], cached: false);
        var low = Recording(3, [("d", 0.2f)]);
        var embedded = new List<string>();

        var hits = await Core().RankAsync([bad.Directory, new_.Directory, low.Directory], "m", Query, texts =>
        {
            embedded.AddRange(texts);
            return Embed(texts);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(["b", "c"], embedded);
        Assert.Equal(["b", "c"], hits.Select(h => h.Text));
        Assert.True(File.Exists(bad.PathOf(EmbeddingCache.FileName)));
        Assert.Empty(await Core().RankAsync([], "m", Query, Embed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_cancelled_search_stops_between_recordings()
    {
        var dirs = Enumerable.Range(0, 12).Select(r => Recording(r, [($"{r}", 0f)], cached: false).Directory).ToList();
        using var cancel = new CancellationTokenSource();
        var calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Core().RankAsync(dirs, "m", Query, texts =>
        {
            calls++;
            cancel.Cancel();
            return Embed(texts);
        }, cancel.Token));

        Assert.InRange(calls, 1, 4); // no more than what was read ahead
    }

    [Fact]
    public async Task A_recording_that_starts_during_a_search_gets_the_disk()
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "one processor reads one at a time anyway");
        var recordings = Enumerable.Range(0, 12).Select(r => Recording(r, [($"{r}", 0f)], cached: false)).ToList();
        var core = Core();
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") } });
        core.CaptureSources = () => (null, [new RecordingStateTests.FakeMic()]);
        var embedded = new List<string>();

        await core.RankAsync(recordings.Select(r => r.Directory).ToList(), "m", Query, async texts =>
        {
            if (embedded.Count == 0) await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
            embedded.AddRange(texts);
            // the next one changes now: read one at a time, the search sees it as it is after this
            var next = embedded.Count;
            if (next < recordings.Count)
            {
                var t = Transcript.Create("pt", 1);
                t.Add(0, 1, "later " + next, "SPEAKER_00");
                recordings[next].WriteTranscript(t);
            }
            return await Embed(texts);
        }, TestContext.Current.CancellationToken);
        await core.StopRecordingAsync();

        // the first batch (4 at most) was read before the recording started
        Assert.All(embedded.Skip(4), text => Assert.StartsWith("later", text));
    }

    [Fact]
    public async Task What_was_searched_is_not_held()
    {
        // 30 recordings of 500 segments with vectors of 384: 25 MB and more when held together
        var dirs = Enumerable.Range(0, 30)
            .Select(r => Recording(r, Enumerable.Range(0, 500).Select(i => ($"recording {r}, segment {i} of a meeting", 0.5f)).ToList(), dimensions: 384).Directory)
            .ToList();
        dirs.Add(Recording(99, [("last", 0f)], cached: false).Directory); // embedded last: the moment to look
        long held = 0;
        var core = Core();
        var before = GC.GetTotalMemory(forceFullCollection: true);

        await core.RankAsync(dirs, "m", Query, texts =>
        {
            held = GC.GetTotalMemory(forceFullCollection: true) - before;
            return Embed(texts);
        }, TestContext.Current.CancellationToken);

        Assert.InRange(held, long.MinValue, 10_000_000);
    }
}
