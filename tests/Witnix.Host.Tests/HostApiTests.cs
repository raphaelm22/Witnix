using System.Text.Json.Nodes;
using StreamJsonRpc;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

sealed class MemorySecrets : ISecretStore
{
    public readonly Dictionary<string, string> Values = [];
    public string? Get(string name) => Values.GetValueOrDefault(name);
    public void Set(string name, string value) => Values[name] = value;
    public void Delete(string name) => Values.Remove(name);
}

/// HostCore and its pipe, on a temporary profile.
public class HostApiTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-host-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly MemorySecrets secrets = new();

    public void Dispose()
    {
        exit.Cancel();
        Directory.Delete(home, recursive: true);
    }

    HostCore Core() => new(new AppPaths(home), secrets, exit);

    string Recordings => Path.Combine(home, "recordings");

    [Fact]
    public void A_recording_with_a_read_only_file_is_deleted()
    {
        var core = Core();
        core.SaveSettings(new AppSettings { Output = { Directory = Recordings } });
        var dir = Directory.CreateDirectory(Path.Combine(Recordings, "recording_20261210_100125")).FullName;
        var rec = new RecordingFolder(dir);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 10, 10, 1, 25)));
        var audio = Path.Combine(dir, "mic.wav");
        File.WriteAllText(audio, "x");
        File.SetAttributes(audio, FileAttributes.ReadOnly); // as a sync client can leave it
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "sub", "a.txt"), "x");

        core.DeletePermanently([dir]);

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Meetings_are_only_watched_when_something_needs_it()
    {
        var core = Core();
        Assert.False(new AppSettings().General.NameFromMeeting); // off until confirmed with Teams in other languages
        core.SaveSettings(new AppSettings { General = { AutoRecord = false } });
        Assert.False(core.MeetingCheckNeeded()); // idle, nothing to start
        core.SaveSettings(new AppSettings { General = { AutoRecord = true } });
        Assert.True(core.MeetingCheckNeeded());
    }

    [Fact]
    public async Task Ui_gets_state_and_change_events_over_the_pipe()
    {
        var ct = TestContext.Current.CancellationToken;
        var core = Core();
        var pipe = "Witnix.Test." + Guid.NewGuid().ToString("N");
        var serving = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);

        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), ct);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        var changed = new TaskCompletionSource<HostState>();
        api.StateChanged += (_, s) => changed.TrySetResult(s);
        rpc.StartListening();

        Assert.Equal(Ipc.ContractVersion, (await api.HelloAsync(Ipc.ContractVersion, ct)).ContractVersion);
        var idle = await api.GetStateAsync(ct);
        Assert.Equal(RecordingStatus.Idle, idle.Recording);
        Assert.False(idle.LiveTranscribing);

        // live transcription belongs to a recording in progress: with none, the Host refuses
        var refused = await Assert.ThrowsAsync<RemoteInvocationException>(() => api.SetLiveTranscriptionAsync(true, ct));
        Assert.Contains("Nothing is being recorded", refused.Message);

        await api.EnqueueAsync(@"C:\rec\recording_20261023_100000", ct);
        var got = await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal([@"C:\rec\recording_20261023_100000"], got.QueuedJobs);

        await api.ShutdownAsync(ct);
        Assert.True(exit.IsCancellationRequested);
        await serving.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    [Fact]
    public async Task Ui_from_another_contract_version_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var core = Core();
        var pipe = "Witnix.Test." + Guid.NewGuid().ToString("N");
        var serving = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), ct);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        rpc.StartListening();
        await Assert.ThrowsAsync<RemoteInvocationException>(() => api.HelloAsync(Ipc.ContractVersion + 1, ct));
        exit.Cancel();
        await serving;
    }

    [Fact]
    public void First_run_imports_the_python_settings_and_moves_the_token()
    {
        var pythonDir = Path.Combine(home, ".talktrack");
        Directory.CreateDirectory(pythonDir);
        File.WriteAllText(Path.Combine(pythonDir, "settings.json"),
            new JsonObject
            {
                ["output"] = new JsonObject { ["directory"] = Recordings },
                ["transcription"] = new JsonObject { ["language"] = "pt" },
                ["diarization"] = new JsonObject { ["hf_token"] = "hf_fake" },
            }.ToJsonString());

        var core = Core();

        Assert.Equal(Recordings, core.Settings.Output.Directory);
        Assert.Equal("pt", core.Settings.Transcription.Language);
        Assert.Equal("hf_fake", secrets.Values[SecretNames.HuggingFaceToken]);
        Assert.DoesNotContain("hf_fake", File.ReadAllText(Path.Combine(home, ".witnix", "settings.json")));
    }

    RecordingFolder NewRecording(string name = "recording_20261023_100000")
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Recordings, name)).FullName);
        var t = Transcript.Create("pt", 10);
        t.Add(0, 2, "bom dia", "SPEAKER_00");
        t.Add(2, 4, "tudo bem", "SPEAKER_01");
        rec.WriteTranscript(t);
        return rec;
    }

    [Fact]
    public void An_edit_keeps_the_first_original_text()
    {
        var core = Core();
        var rec = NewRecording();
        core.EditSegment(rec.Directory, 1, "tudo bem?");
        core.EditSegment(rec.Directory, 1, "tudo bem??");
        var s = rec.ReadTranscript()!.Segments[1];
        Assert.Equal("tudo bem??", s.Text);
        Assert.Equal("tudo bem", s.OriginalText);
    }

    [Fact]
    public void Tags_are_cleaned_and_kept_beside_what_the_metadata_already_has()
    {
        var core = Core();
        var rec = NewRecording();
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Name = "Daily";
        rec.WriteMetadata(meta);

        core.SetTags(rec.Directory, [" #Produto", "1-on-1", "produto", "", "Arquitetura "]);
        var saved = rec.ReadMetadata()!;
        Assert.Equal(["Produto", "1-on-1", "Arquitetura"], saved.Tags);
        Assert.Equal("Daily", saved.Name);

        core.SetTags(rec.Directory, []);
        Assert.Empty(rec.ReadMetadata()!.Tags);
        Assert.DoesNotContain("tags", File.ReadAllText(rec.PathOf(RecordingFolder.MetadataFile)));
    }

    [Fact]
    public void Speaker_names_rewrite_the_transcript_and_its_text()
    {
        var core = Core();
        var rec = NewRecording();
        core.SaveSpeakerNames(rec.Directory, new Dictionary<string, string> { ["SPEAKER_00"] = "Ana" });
        Assert.Equal("Ana", rec.ReadTranscript()!.Segments[0].SpeakerName);
        Assert.Equal("[00:00:00 -> 00:00:02] [Ana] bom dia\n[00:00:02 -> 00:00:04] [SPEAKER_01] tudo bem",
            File.ReadAllText(rec.PathOf(RecordingFolder.TranscriptTextFile)));
    }

    [Fact]
    public async Task A_recording_interrupted_by_a_crash_is_recovered_and_queued()
    {
        var core = Core();
        core.SaveSettings(new AppSettings { Output = { Directory = Recordings } });
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Recordings, "recording_20261023_110000")).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now)); // provisional: no stopped_at
        await using (var w = new ChunkWriter(rec.PathOf(RecordingCapture.MicFile), 16000)) w.Put(new float[16000 * 3]);

        await core.RecoverAsync();

        var meta = rec.ReadMetadata()!;
        Assert.False(meta.IsOpen);
        Assert.True(meta.Recovered);
        Assert.Equal(3, meta.Duration!.Value, 1);
        Assert.True(File.Exists(rec.PathOf(RecordingCapture.CombinedFile)));
        Assert.Contains(rec.Directory, core.Queue.Snapshot());
    }

    [Fact]
    public async Task A_continued_part_is_joined_after_the_recording_and_queued_from_where_it_starts()
    {
        var core = Core();
        core.SaveSettings(new AppSettings { Output = { Directory = Recordings } });
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Recordings, "recording_20261030_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        await using (var w = new ChunkWriter(rec.PathOf(RecordingCapture.MicFile), 16000)) w.Put(Enumerable.Repeat(0.5f, 16000 * 4).ToArray());
        await using (var w = new ChunkWriter(rec.PathOf(RecordingCapture.SystemFile), 16000)) w.Put(Enumerable.Repeat(0.25f, 16000 * 4).ToArray());
        WavMixer.Mix([rec.PathOf(RecordingCapture.MicFile), rec.PathOf(RecordingCapture.SystemFile)], rec.PathOf(RecordingCapture.CombinedFile), WavMixer.Normalize.Always);
        meta.Stop(new DateTime(2026, 10, 30, 10, 0, 4), 4, new Dictionary<string, string>
        {
            ["mic"] = rec.PathOf(RecordingCapture.MicFile), ["system"] = rec.PathOf(RecordingCapture.SystemFile), ["combined"] = rec.PathOf(RecordingCapture.CombinedFile),
        });
        meta.BeginPart(new DateTime(2026, 10, 30, 10, 12, 0), 4);
        rec.WriteMetadata(meta);
        // the Host died while the second part was recorded: only the microphone had audio in it
        var part = Directory.CreateDirectory(RecordingSession.PartDirectory(rec, 2)).FullName;
        await using (var w = new ChunkWriter(Path.Combine(part, RecordingCapture.MicFile), 16000)) w.Put(Enumerable.Repeat(-0.5f, 16000 * 2).ToArray());

        await core.RecoverAsync();

        var back = rec.ReadMetadata()!;
        Assert.False(back.IsOpen);
        Assert.Equal(6, back.Duration!.Value, 2);
        Assert.Equal([0, 4], back.Parts.Select(p => p.Offset));
        Assert.Equal(4, back.TranscribeFrom);
        Assert.False(Directory.Exists(part));
        var mic = AudioFile.ReadWav(rec.PathOf(RecordingCapture.MicFile)).Samples;
        var system = AudioFile.ReadWav(rec.PathOf(RecordingCapture.SystemFile)).Samples;
        Assert.Equal(16000 * 6, mic.Length);
        Assert.Equal(16000 * 6, system.Length); // silence where the part had none
        Assert.Equal(-0.5f, mic[^1], 3);
        Assert.Equal(0f, system[^1]);
        Assert.Equal(16000 * 6, AudioFile.ReadWav(rec.PathOf(RecordingCapture.CombinedFile)).Samples.Length);
        Assert.Contains(rec.Directory, core.Queue.Snapshot());
    }

    [Fact]
    public void Segments_take_the_speaker_of_the_turn_they_overlap_most()
    {
        var labels = JobRunner.ByOverlap([(0, 2), (2, 5), (9, 10)],
            [new SpeakerTurn(0, 2.5, "SPEAKER_00"), new SpeakerTurn(2.5, 6, "SPEAKER_01")]);
        Assert.Equal(["SPEAKER_00", "SPEAKER_01", "Unknown"], labels);
    }
}
