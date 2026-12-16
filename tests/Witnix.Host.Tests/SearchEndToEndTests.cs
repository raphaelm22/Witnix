using System.Diagnostics;
using Witnix.Core.Search;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Semantic search through HostCore and the real Worker, on copies of real transcripts. Local
/// only: WITNIX_RECORDINGS (transcripts are copied, never written) and WITNIX_MINILM (the
/// model, so the test does not download it).
public class SearchEndToEndTests
{
    [Fact]
    public async Task Semantic_search_finds_by_meaning_and_caches_the_embeddings()
    {
        var recordings = Environment.GetEnvironmentVariable("WITNIX_RECORDINGS");
        var minilm = Environment.GetEnvironmentVariable("WITNIX_MINILM");
        if (recordings is null || minilm is null) Assert.Skip("set WITNIX_RECORDINGS and WITNIX_MINILM");
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("tt-search-").FullName;
        using var exit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var paths = new AppPaths(home);
            var model = Path.Combine(paths.Models, "all-MiniLM-L6-v2");
            Directory.CreateDirectory(model);
            File.Copy(Path.Combine(minilm, "model.onnx"), Path.Combine(model, "model.onnx"));
            File.Copy(Path.Combine(minilm, "vocab.txt"), Path.Combine(model, "vocab.txt"));
            var root = Path.Combine(home, "recordings");
            foreach (var src in Directory.GetDirectories(recordings, "recording_*").Where(d => File.Exists(Path.Combine(d, "transcript.json"))).Take(3))
            {
                var dst = Directory.CreateDirectory(Path.Combine(root, Path.GetFileName(src))).FullName;
                File.Copy(Path.Combine(src, "transcript.json"), Path.Combine(dst, "transcript.json"));
            }

            var core = new HostCore(paths, new MemorySecrets(), exit);
            core.SaveSettings(new AppSettings { Output = { Directory = root } });
            await using var worker = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")), "--home", home);
            core.Worker = worker;

            var sw = Stopwatch.StartNew();
            var first = await core.SearchAsync("próximos passos e responsáveis", semantic: true, ct);
            var firstSeconds = sw.Elapsed.TotalSeconds;
            sw.Restart();
            var second = await core.SearchAsync("próximos passos e responsáveis", semantic: true, ct);
            var secondSeconds = sw.Elapsed.TotalSeconds;

            TestContext.Current.TestOutputHelper?.WriteLine($"first {firstSeconds:F1}s, cached {secondSeconds:F1}s, {first.Count} hits, best {first.FirstOrDefault()?.Score:F2}");
            Assert.NotEmpty(first);
            Assert.All(first, h => Assert.True(h.Score > TranscriptSearch.SemanticMinScore));
            Assert.Equal(first.Select(h => (h.RecordingDirectory, h.SegmentIndex)), second.Select(h => (h.RecordingDirectory, h.SegmentIndex)));
            Assert.All(Directory.GetDirectories(root), d => Assert.True(File.Exists(Path.Combine(d, EmbeddingCache.FileName))));
            Assert.True(secondSeconds < firstSeconds / 2, "the second search should come from the cache");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
