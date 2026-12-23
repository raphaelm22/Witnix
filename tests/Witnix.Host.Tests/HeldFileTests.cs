using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host.Tests;

/// Voice profiles or settings held by another program: nothing is lost and nothing else fails.
[Collection("HostLog")]
public sealed class HeldFileTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-held-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    AppPaths Paths => new(home);

    // FileShare.Delete: no reading, but moving it away would work; Read: reading works, writing not
    static FileStream Hold(string path, FileShare share = FileShare.Delete) => new(path, FileMode.Open, FileAccess.Read, share);

    HostCore Core()
    {
        var core = new HostCore(Paths, new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            Diarization = { VoiceProfiles = true },
        });
        return core;
    }

    string Profiles()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.VoiceProfiles)!);
        new VoiceProfileStore(Paths.VoiceProfiles).SetRecording("one",
            new Dictionary<string, (string, double[])> { ["S"] = ("Ana", [1, 0]) });
        return File.ReadAllText(Paths.VoiceProfiles);
    }

    RecordingFolder Recording()
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261212_100000")).FullName);
        RecordingVoices.SaveEmbeddings(rec, new Dictionary<string, double[]> { ["SPEAKER_00"] = [0, 1] });
        return rec;
    }

    void AssertProfilesIntact(string text)
    {
        Assert.Equal(text, File.ReadAllText(Paths.VoiceProfiles));
        Assert.False(File.Exists(Paths.VoiceProfiles + ".bak"));
    }

    static readonly Dictionary<string, string> Bruno = new() { ["SPEAKER_00"] = "Bruno" };
    static readonly Dictionary<string, double[]> Voice = new() { ["SPEAKER_00"] = [0, 1] };

    [Fact]
    public void Naming_a_speaker_with_held_profiles_keeps_the_name_and_logs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var core = Core();
        var text = Profiles();
        var rec = Recording();
        var changed = new List<string>();
        core.RecordingChanged += (_, d) => changed.Add(d);
        HostLog.Init(Paths.Logs);

        using (Hold(Paths.VoiceProfiles))
            core.SaveSpeakerNames(rec.Directory, Bruno);

        AssertProfilesIntact(text);
        Assert.Equal("Bruno", rec.ReadSpeakerNames()["SPEAKER_00"]);
        Assert.Equal([rec.Directory], changed);
        Assert.Contains("voice profiles", string.Concat(Directory.GetFiles(Paths.Logs).Select(File.ReadAllText)));
    }

    [Fact]
    public void Deleting_a_held_profile_fails_for_the_caller()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var core = Core();
        var text = Profiles();
        using (Hold(Paths.VoiceProfiles))
            Assert.ThrowsAny<IOException>(() => core.DeleteVoiceProfile("Ana"));
        AssertProfilesIntact(text);
    }

    [Theory]
    [InlineData(FileShare.Delete)] // not readable: nobody is matched
    [InlineData(FileShare.Read)] // readable, not writable: the recording's voices are not learned
    public void The_end_of_a_job_goes_on_with_held_profiles(FileShare share)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var text = Profiles();
        var rec = Recording();
        rec.WriteSpeakerNames(Bruno);
        string? note;

        using (Hold(Paths.VoiceProfiles, share))
            note = JobRunner.ApplyVoices(rec, Voice, new VoiceProfileStore(Paths.VoiceProfiles));

        Assert.NotNull(note);
        AssertProfilesIntact(text);
        Assert.Equal("Bruno", rec.ReadSpeakerNames()["SPEAKER_00"]);
    }

    [Fact]
    public void The_end_of_a_job_applies_the_voices_when_nothing_is_held()
    {
        Profiles();
        var rec = Recording();
        Assert.Null(JobRunner.ApplyVoices(rec, new Dictionary<string, double[]> { ["SPEAKER_00"] = [1, 0] },
            new VoiceProfileStore(Paths.VoiceProfiles)));
        Assert.Equal("Ana", rec.ReadSpeakerNames()["SPEAKER_00"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the first run, importing the Python app's
    public async Task Held_settings_are_waited_for_when_the_host_starts(bool python)
    {
        var paths = Paths;
        var path = python ? paths.PythonSettings : paths.Settings;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (python) File.WriteAllText(path, """{"general": {"min_recording_length": 42}}""");
        else new AppSettings { General = { MinRecordingLength = 42 } }.Save(path);
        var text = File.ReadAllText(path);

        var held = Hold(path);
        // longer than one round of retries
        var release = Task.Delay(1800, TestContext.Current.CancellationToken).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        var core = new HostCore(paths, new MemorySecrets(), exit);
        await release;

        Assert.Equal(42, core.Settings.General.MinRecordingLength);
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void Held_settings_are_not_overwritten_by_a_save()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var core = Core();
        var text = File.ReadAllText(Paths.Settings);
        var before = core.Settings;
        using (Hold(Paths.Settings))
            Assert.ThrowsAny<Exception>(() => core.SaveSettings(new AppSettings()));
        Assert.Same(before, core.Settings);
        Assert.Equal(text, File.ReadAllText(Paths.Settings));
    }
}
