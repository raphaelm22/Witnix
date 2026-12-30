using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Core.Tests;

/// A file another program holds is neither corrupt nor missing: it stays exactly as it is.
public sealed class HeldFileTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-held-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    // cannot be read, but can be moved or deleted: what let a held file be moved to ".bak"
    static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Delete);

    static readonly Dictionary<string, (string, double[])> Bruno = new() { ["S"] = ("Bruno", [0, 1]) };

    (VoiceProfileStore Store, string Text) Profiles()
    {
        var store = new VoiceProfileStore(Path.Combine(dir, "voice_profiles.json"));
        store.SetRecording("one", new Dictionary<string, (string, double[])> { ["S"] = ("Ana", [1, 0]) });
        return (store, File.ReadAllText(store.Path));
    }

    static void AssertIntact(string path, string text)
    {
        Assert.Equal(text, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Held_profiles_are_not_overwritten_when_a_speaker_is_named()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var (store, text) = Profiles();
        using (Hold(store.Path))
            Assert.ThrowsAny<IOException>(() => store.SetRecording("two", Bruno));
        AssertIntact(store.Path, text);
    }

    [Fact]
    public void Held_profiles_fail_a_delete()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var (store, text) = Profiles();
        using (Hold(store.Path))
            Assert.ThrowsAny<IOException>(() => store.DeleteProfile("Ana"));
        AssertIntact(store.Path, text);
    }

    [Fact]
    public async Task Profiles_let_go_during_the_retry_are_read()
    {
        var (store, _) = Profiles();
        var held = Hold(store.Path);
        var release = Task.Factory.StartNew(() => { Thread.Sleep(200); held.Dispose(); }, // a thread of its own: see Later in Host.Tests
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(store.SetRecording("two", Bruno));
        await release;
        Assert.Equal(["Ana", "Bruno"], store.Summary().Select(p => p.Name));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{"version": 1}""")]
    public void Corrupt_profiles_are_moved_aside(string text)
    {
        var store = new VoiceProfileStore(Path.Combine(dir, "voice_profiles.json"));
        File.WriteAllText(store.Path, text);
        Assert.Empty(store.Load());
        Assert.False(File.Exists(store.Path));
        Assert.Equal(text, File.ReadAllText(store.Path + ".bak"));
    }

    [Fact]
    public void Missing_files_are_empty()
    {
        Assert.Empty(new VoiceProfileStore(Path.Combine(dir, "none", "voice_profiles.json")).Load());
        Assert.Null(AppSettings.Load(Path.Combine(dir, "none", "settings.json")).ImportedFrom);
        Assert.NotNull(AppSettings.TryLoad(Path.Combine(dir, "settings.json")));
    }

    string Settings()
    {
        var path = Path.Combine(dir, "settings.json");
        new AppSettings { General = { MinRecordingLength = 42 } }.Save(path);
        return path;
    }

    [Fact]
    public void Held_settings_never_become_defaults()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var path = Settings();
        var text = File.ReadAllText(path);
        using (Hold(path))
        {
            Assert.ThrowsAny<IOException>(() => AppSettings.Load(path));
            Assert.Null(AppSettings.TryLoad(path)); // the UI thread's: one try, no wait
            Assert.ThrowsAny<Exception>(() => new AppSettings().Save(path));
        }
        AssertIntact(path, text);
        Assert.Equal(42, AppSettings.TryLoad(path)!.General.MinRecordingLength);
    }

    [Fact]
    public void Corrupt_settings_are_moved_aside()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal(5, AppSettings.Load(path).General.MinRecordingLength);
        Assert.True(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Held_python_settings_are_not_taken_as_missing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{}");
        using (Hold(path))
            Assert.ThrowsAny<IOException>(() => SettingsImporter.Import(path));
        Assert.NotNull(SettingsImporter.Import(path));
    }
}
