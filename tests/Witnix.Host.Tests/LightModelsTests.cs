using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Worker;
using Witnix.Worker.Models;

namespace Witnix.Host.Tests;

/// What the Worker says the light engine needs, per language, and how its packs arrive.
public sealed class LightModelsTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-light-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    sealed class Serving(byte[] body) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    ModelStore Store(HttpMessageHandler? handler = null) =>
        new(Path.Combine(home, "models"), Path.Combine(home, "runtimes"), Path.Combine(home, "hf"), new HttpClient(handler ?? new Serving([])));

    static void NeedsTheLibrary()
    {
        if (!OperatingSystem.IsWindows() || Inference.Tiny.TinyAsr.Unavailable() is not null) Assert.Skip("needs build/build-tinyasr.ps1");
    }

    [Theory]
    [InlineData("pt", "light")]
    [InlineData("it", "light")]
    [InlineData("de", "light_fr_de")]
    [InlineData(null, "light,light_fr_de,lid")]
    public void The_light_engine_needs_the_packs_of_its_language(string? language, string packs)
    {
        NeedsTheLibrary();

        var status = Store().Status(Device.Cpu, null, TranscriptionEngine.Light, language);

        Assert.Equal(TranscriptionEngine.Light, status.Engine);
        Assert.Null(status.LightUnavailable);
        Assert.Equal([.. packs.Split(','), "vad"], status.Models.Select(m => m.Name).Where(ModelsStatus.IsForTranscription));
        // what the screens announce is what is fetched
        Assert.Equal(LightEngine.DownloadBytes(language), status.Models.Where(m => m.Name is "light" or "light_fr_de" or "lid").Sum(m => m.Bytes));
        Assert.False(status.TranscriptionReady);
    }

    [Fact]
    public void Automatic_on_the_CPU_is_light_and_is_ready_with_its_packs()
    {
        NeedsTheLibrary();
        var store = Store();
        Directory.CreateDirectory(store.TinyDir);
        File.WriteAllText(Path.Combine(store.TinyDir, "en-es-it-pt.tzf"), "");

        var status = store.Status(Device.Cpu, null, TranscriptionEngine.Auto, "pt");

        Assert.Equal(TranscriptionEngine.Light, status.Engine);
        Assert.Equal(File.Exists(store.VadPath), status.TranscriptionReady);
    }

    [Theory]
    [InlineData(TranscriptionEngine.Whisper, "pt")]
    [InlineData(TranscriptionEngine.Light, "ja")]
    public void Whisper_needs_its_own_model(TranscriptionEngine engine, string language)
    {
        var status = Store().Status(Device.Cpu, null, engine, language);

        Assert.Equal(TranscriptionEngine.Whisper, status.Engine);
        Assert.Null(status.LightUnavailable);
        Assert.Contains(status.Models, m => m.Name == "whisper");
        Assert.DoesNotContain(status.Models, m => m.Name is "light" or "light_fr_de" or "lid");
    }

    [Fact]
    public void Without_the_library_it_is_Whisper_and_says_why()
    {
        var store = Store();
        store.LightLibrary = Path.Combine(home, "nothing");

        var status = store.Status(Device.Cpu, null, TranscriptionEngine.Light, "pt");

        Assert.Equal(TranscriptionEngine.Whisper, status.Engine);
        if (!OperatingSystem.IsMacOS()) Assert.Contains("tinyasr.dll", status.LightUnavailable);
        Assert.Contains(status.Models, m => m.Name == "whisper");
    }

    static byte[] Gz(string text)
    {
        var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionMode.Compress)) gz.Write(System.Text.Encoding.UTF8.GetBytes(text));
        return packed.ToArray();
    }

    [Fact]
    public async Task A_pack_is_unpacked_once_its_hash_matches()
    {
        var body = Gz("the model");
        var serving = new Serving(body);
        var target = Path.Combine(home, "models", "tinyasr", "a.tzf");
        var store = Store(serving);
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));

        await store.DownloadGzAsync("https://models/a.tzf.gz", target, sha, "a", _ => { }, TestContext.Current.CancellationToken);
        // again, as after a crash that left the downloaded file behind: nothing is fetched twice
        File.Delete(target);
        File.WriteAllBytes(target + ".gz", body);
        await store.DownloadGzAsync("https://models/a.tzf.gz", target, sha, "a", _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal("the model", File.ReadAllText(target));
        Assert.Equal([target], Directory.GetFiles(Path.GetDirectoryName(target)!));
        Assert.Equal(1, serving.Requests);
    }

    [Fact]
    public async Task A_pack_with_the_wrong_hash_is_not_kept()
    {
        var target = Path.Combine(home, "models", "tinyasr", "a.tzf");
        var store = Store(new Serving(Gz("something else")));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.DownloadGzAsync("https://models/a.tzf.gz", target, new string('0', 64), "a", _ => { }, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(target));
    }
}
