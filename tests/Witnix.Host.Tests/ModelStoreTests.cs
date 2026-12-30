using System.Net;
using System.Reflection;
using System.Text;
using Witnix.Core.Settings;
using Witnix.Worker.Models;

namespace Witnix.Host.Tests;

/// What the Worker downloads: pinned revisions, and nothing that does not check out is kept.
public sealed class ModelStoreTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-models-").FullName;
    readonly List<string> requested = [];

    public void Dispose() => Directory.Delete(home, recursive: true);

    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(answer(request));
    }

    ModelStore Store(Func<string, HttpResponseMessage> answer) => new(Path.Combine(home, "models"), Path.Combine(home, "runtimes"), Path.Combine(home, "hub"),
        new HttpClient(new Fake(r =>
        {
            requested.Add(r.RequestUri!.ToString());
            return answer(r.RequestUri.ToString());
        })));

    static HttpResponseMessage Body(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };

    string[] Files() => Directory.Exists(home) ? Directory.GetFiles(home, "*", SearchOption.AllDirectories) : [];

    [Fact]
    public void Every_revision_and_hash_is_pinned()
    {
        var constants = typeof(ModelStore).GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.IsLiteral).ToDictionary(f => f.Name, f => (string?)f.GetRawConstantValue()?.ToString());
        var revisions = constants.Where(c => c.Key.EndsWith("Revision", StringComparison.Ordinal)).Select(c => c.Value)
            .Concat(WhisperModels.All.Select(m => m.OpenVinoRevision)).ToList();
        var hashes = constants.Where(c => c.Key.EndsWith("Sha256", StringComparison.Ordinal)).Select(c => c.Value)
            .Concat(WhisperModels.All.Select(m => m.GgmlSha256)).ToList();

        Assert.Contains("PldaRevision", constants.Keys);
        Assert.Contains("PldaModelSha256", constants.Keys);
        Assert.All(revisions, r => Assert.Matches("^[0-9a-f]{40}$", r));
        Assert.All(hashes, h => Assert.Matches("^[0-9a-f]{64}$", h));
    }

    [Fact]
    public async Task A_file_with_the_wrong_hash_is_discarded()
    {
        var store = Store(_ => Body("not the model"));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsurePldaAsync("token", _ => { }, TestContext.Current.CancellationToken));

        Assert.Contains("SHA-256", e.Message);
        Assert.Empty(Files());
        Assert.DoesNotContain(requested, u => u.Contains("/main", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_part_that_was_already_whole_is_checked_before_it_counts()
    {
        var part = Path.Combine(home, "models", "community-1", "plda", "xvec_transform.npz.part");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllText(part, "not the model");
        var store = Store(_ => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsurePldaAsync("token", _ => { }, TestContext.Current.CancellationToken));

        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_revision_that_is_gone_says_what_could_not_be_downloaded()
    {
        var store = Store(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsurePldaAsync("token", _ => { }, TestContext.Current.CancellationToken));

        Assert.Contains("xvec_transform.npz", e.Message);
    }

    [Fact]
    public void Files_of_our_own_folder_that_do_not_match_are_not_taken_for_the_model()
    {
        Plda(Own);

        Assert.Null(Store(_ => Body("")).PldaPaths);
    }

    [Fact]
    public async Task The_python_apps_snapshot_is_accepted_without_a_token()
    {
        var plda = Plda(Snapshot);
        Plda(Own);
        var log = new List<string>();
        var store = Store(_ => Body(""));
        store.Log = log.Add;

        await store.EnsurePldaAsync(null, _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(plda, "plda.npz"), Path.GetFullPath(store.PldaPaths!.Value.Plda));
        Assert.Single(log);
        Assert.Empty(requested);
    }

    [Fact]
    public void An_incomplete_snapshot_is_not_accepted()
    {
        File.Delete(Path.Combine(Plda(Snapshot), "plda.npz"));

        Assert.Null(Store(_ => Body("")).PldaPaths);
    }

    string Plda(string root)
    {
        var plda = Directory.CreateDirectory(Path.Combine(home, root, "plda")).FullName;
        File.WriteAllText(Path.Combine(plda, "xvec_transform.npz"), "other");
        File.WriteAllText(Path.Combine(plda, "plda.npz"), "other");
        return plda;
    }

    static readonly string Snapshot = Path.Combine("hub", "models--pyannote--speaker-diarization-community-1", "snapshots", "abc");
    static readonly string Own = Path.Combine("models", "community-1");

    [Fact]
    public void A_held_file_is_not_usable_and_fails_nothing()
    {
        var plda = Plda(Own);
        using var held = new FileStream(Path.Combine(plda, "plda.npz"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var other = new FileStream(Path.Combine(plda, "xvec_transform.npz"), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Null(Store(_ => Body("")).PldaPaths);
    }

    [Fact]
    public void A_broken_link_is_not_usable_and_fails_nothing()
    {
        var plda = Plda(Snapshot);
        var file = Path.Combine(plda, "xvec_transform.npz");
        File.Delete(file);
        try { File.CreateSymbolicLink(file, Path.Combine(home, "gone")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Assert.Skip("no right to create links here"); }

        Assert.Null(Store(_ => Body("")).PldaPaths);
    }

    [Fact]
    public async Task A_file_without_a_hash_and_the_wrong_size_is_discarded()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "a Mac downloads no model repository");
        var store = Store(url => url.Contains("/tree/", StringComparison.Ordinal)
            ? Body("""[{"type":"file","path":"generation_config.json","size":100}]""")
            : Body("short"));

        var e = await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.EnsureWhisperAsync("CPU", WhisperModels.Get(null), _ => { }, TestContext.Current.CancellationToken));

        Assert.Contains("size", e.Message);
        Assert.Empty(Files());
        Assert.DoesNotContain(requested, u => u.Contains("/main", StringComparison.Ordinal));
    }
}
