using Witnix.Core.IO;
using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.Core.Tests;

public class SearchTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("recording_").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void Text_search_ignores_case_and_accents()
    {
        var rec = new RecordingFolder(dir);
        var t = Transcript.Create("pt", 10);
        t.Add(0, 1, "Vamos marcar a REUNIÃO de amanhã");
        t.Add(1, 2, "outra coisa");
        rec.WriteTranscript(t);

        var hits = TranscriptSearch.Text([dir], "reuniao", ct: TestContext.Current.CancellationToken);
        Assert.Single(hits);
        Assert.Equal(0, hits[0].SegmentIndex);
    }

    [Fact]
    public void Embedding_cache_round_trips_and_drops_another_model()
    {
        var rec = new RecordingFolder(dir);
        var vectors = new Dictionary<string, float[]>
        {
            [EmbeddingCache.Hash("olá")] = [0.5f, -0.25f, 1f],
            [EmbeddingCache.Hash("tchau")] = [1f, 0f, 0f],
        };
        EmbeddingCache.Save(rec, "model-a", vectors);

        var back = EmbeddingCache.Load(rec, "model-a");
        Assert.Equal(vectors.Keys.Order(), back.Keys.Order());
        Assert.Equal([0.5f, -0.25f, 1f], back[EmbeddingCache.Hash("olá")]);
        Assert.Empty(EmbeddingCache.Load(rec, "model-b"));
    }

    [Fact]
    public void Npz_written_here_reads_back_with_its_types()
    {
        var path = Path.Combine(dir, "x.npz");
        Npz.Write(path, new Dictionary<string, object> { ["name"] = "ação", ["m"] = new[] { new[] { 1f, 2f }, new[] { 3f, 4f } } });
        var z = Npz.Read(path);
        Assert.Equal("ação", z["name"].Strings![0]);
        Assert.Equal([2, 2], z["m"].Shape);
        Assert.Equal([1.0, 2, 3, 4], z["m"].Numbers!);
    }

    [Fact]
    public void Semantic_keeps_the_top_scores_above_the_floor()
    {
        float[] q = [1, 0];
        var hits = TranscriptSearch.Semantic([
            ("a", 0, 0, "near", [0.9f, 0.1f]),
            ("a", 1, 1, "far", [0.1f, 0.9f]),
            ("b", 0, 0, "middle", [0.5f, 0.5f]),
        ], q);
        Assert.Equal(["near", "middle"], hits.Select(h => h.Text));
    }
}
