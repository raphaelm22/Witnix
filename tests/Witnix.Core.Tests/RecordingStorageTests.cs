using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public sealed class RecordingStorageTests : IDisposable
{
    static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0);
    readonly string root = Directory.CreateTempSubdirectory("witnix-teste-storage-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    RecordingFolder Recording(string name, DateTime? started = null, bool stopped = true)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_" + name)).FullName);
        var meta = RecordingMetadata.Start(rec, started ?? Now.AddDays(-40));
        if (stopped) meta.Stop(started ?? Now.AddDays(-40), 60, new Dictionary<string, string>());
        rec.WriteMetadata(meta);
        return rec;
    }

    static void Put(RecordingFolder rec, string file, int bytes) => File.WriteAllBytes(rec.PathOf(file), new byte[bytes]);

    static void Transcribe(RecordingFolder rec, string speaker)
    {
        var t = Transcript.Create("pt", 10);
        t.Add(0, 1, "oi", speaker);
        rec.WriteTranscript(t);
    }

    [Fact]
    public void Audio_is_the_mic_system_and_combined_tracks_and_nothing_else()
    {
        var rec = Recording("a");
        foreach (var file in new[] { "mic_audio.wav", "system_audio.wav", "combined_audio.mp3", "mic1_raw.wav", "mic2_raw.wav", "voice.wav", "notes.txt", "shot.png" })
            Put(rec, file, 10);
        var meta = rec.ReadMetadata()!;
        // a track under another name, stored with the path the folder had before it was moved; one outside stays
        var outside = Path.Combine(root, "outside.wav");
        File.WriteAllText(outside, "x");
        meta.Stop(Now, 60, new Dictionary<string, string> { ["mic"] = @"Z:\old\meeting.wav", ["system"] = outside });
        rec.WriteMetadata(meta);
        Put(rec, "meeting.wav", 10);

        Assert.Equal(["combined_audio.mp3", "meeting.wav", "mic1_raw.wav", "mic2_raw.wav", "mic_audio.wav", "system_audio.wav"],
            RecordingStorage.AudioFiles(rec).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.All(RecordingStorage.AudioFiles(rec), f => Assert.Equal(rec.Directory, Path.GetDirectoryName(f)));
    }

    [Fact]
    public void Scan_says_the_folder_the_user_put_it_in()
    {
        var rec = Recording("a");
        Assert.Null(Assert.Single(RecordingStorage.Scan(root)).Folder);

        var meta = rec.ReadMetadata()!;
        meta.Folder = FolderPath.Parse("Clientes/Acme");
        rec.WriteMetadata(meta);

        Assert.Equal("Clientes › Acme", Assert.Single(RecordingStorage.Scan(root)).Folder?.Display);
    }

    [Fact]
    public void Scan_adds_up_every_file_and_the_audio_apart()
    {
        var rec = Recording("a");
        Put(rec, "mic_audio.wav", 100);
        Put(rec, "combined_audio.wav", 200);
        Directory.CreateDirectory(rec.PathOf("shots"));
        Put(rec, Path.Combine("shots", "1.png"), 7);
        Transcribe(rec, "SPEAKER_00");
        Recording("open", stopped: false);
        Directory.CreateDirectory(Path.Combine(root, "recording_no_metadata"));

        var uses = RecordingStorage.Scan(root).OrderBy(u => u.Directory).ToList();

        Assert.Equal(2, uses.Count);
        var a = uses[0];
        Assert.Equal(300, a.AudioBytes);
        Assert.Equal(Directory.EnumerateFiles(rec.Directory, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length), a.Bytes);
        Assert.Equal(Now.AddDays(-40), a.Started);
        Assert.True(a.Transcribed && a.SpeakersIdentified && !a.Open);
        Assert.True(uses[1].Open);
        Assert.Empty(RecordingStorage.Scan(Path.Combine(root, "missing")));
    }

    [Theory]
    [InlineData("You", null, false)]
    [InlineData("Remote", null, false)]
    [InlineData("Unknown", null, false)]
    [InlineData("Remote", "  ", false)]
    [InlineData("Remote", "Ana", true)]
    [InlineData("SPEAKER_01", null, true)]
    public void The_fallback_labels_identify_nobody_until_named(string label, string? name, bool identified)
    {
        var rec = Recording("a");
        Put(rec, "mic_audio.wav", 10);
        Transcribe(rec, label);
        if (name is not null) rec.WriteSpeakerNames(new Dictionary<string, string> { [label] = name });

        Assert.Equal(identified, Assert.Single(RecordingStorage.Scan(root)).SpeakersIdentified);
    }

    [Fact]
    public void A_meetings_age_counts_from_when_its_last_part_stopped()
    {
        var rec = Recording("a", Now.AddDays(-90));
        Put(rec, "mic_audio.wav", 10);
        Transcribe(rec, "SPEAKER_00");
        var meta = rec.ReadMetadata()!;
        meta.BeginPart(Now.AddDays(-3), 60);
        meta.EndPart(Now.AddDays(-2), 60, new Dictionary<string, string>());
        meta.TranscribeFrom = null; // the new part has its text
        rec.WriteMetadata(meta);

        var use = Assert.Single(RecordingStorage.Scan(root));

        Assert.False(use.Recommended(Now));
        Assert.Equal(Now.AddDays(-90), use.Started);
        Assert.True(use.Recommended(Now.AddDays(29)));
    }

    [Fact]
    public void A_draft_is_not_a_transcription()
    {
        var rec = Recording("a");
        Put(rec, "mic_audio.wav", 10);
        Transcribe(rec, "SPEAKER_00");
        var meta = rec.ReadMetadata()!;
        meta.DraftFrom = 0;
        rec.WriteMetadata(meta);

        // deleting its audio would leave the draft as all there ever is
        Assert.False(Assert.Single(RecordingStorage.Scan(root)).Transcribed);
    }

    [Theory]
    [InlineData(31, "SPEAKER_00", true, false, true)]
    [InlineData(30, "SPEAKER_00", true, false, false)] // not yet more than 30 days
    [InlineData(31, "", true, false, false)] // speakers not identified
    [InlineData(31, null, true, false, false)] // no transcript
    [InlineData(31, "SPEAKER_00", false, false, false)] // no audio to delete
    [InlineData(31, "SPEAKER_00", true, true, false)] // a continued part waits for its transcript
    public void Recommended_is_a_mature_transcript(int days, string? speaker, bool audio, bool partPending, bool recommended)
    {
        var rec = Recording("a", Now.AddDays(-days));
        if (audio) Put(rec, "mic_audio.wav", 10);
        if (speaker is not null) Transcribe(rec, speaker);
        if (partPending) { var m = rec.ReadMetadata()!; m.TranscribeFrom = 30; rec.WriteMetadata(m); }

        Assert.Equal(recommended, Assert.Single(RecordingStorage.Scan(root)).Recommended(Now));
    }
}
