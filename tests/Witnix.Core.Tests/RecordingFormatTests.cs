using System.Text.Json.Nodes;
using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class RecordingFormatTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("recording_20261016_151340-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void Transcript_round_trip_keeps_fields_this_app_does_not_know()
    {
        const string json = """
            {"segments": [{"start": 1.5, "end": 3.0, "text": "olá", "speaker": "SPEAKER_00", "confidence": 0.0,
                           "future_field": {"x": 1}}],
             "language": "pt", "duration": 912.4, "added_by_upstream": true}
            """;
        File.WriteAllText(Path.Combine(dir, RecordingFolder.TranscriptFile), json);
        var rec = new RecordingFolder(dir);

        var t = rec.ReadTranscript()!;
        t.Segments[0].Text = "olá, tudo bem";
        rec.WriteTranscript(t);

        var back = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, RecordingFolder.TranscriptFile)))!;
        Assert.True(back["added_by_upstream"]!.GetValue<bool>());
        Assert.Equal(1, back["segments"]![0]!["future_field"]!["x"]!.GetValue<int>());
        Assert.Equal("olá, tudo bem", back["segments"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("pt", rec.ReadTranscript()!.Language);
    }

    [Fact]
    public void Speaker_name_is_written_only_for_named_speakers()
    {
        var t = Transcript.Create("pt", 10);
        t.Add(0, 1, "a", "SPEAKER_00");
        t.Add(1, 2, "b", "SPEAKER_01");
        t.ApplySpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana", ["SPEAKER_01"] = "" });

        Assert.Equal("Ana", t.Segments[0].SpeakerName);
        Assert.False(t.Segments[1].Node.ContainsKey("speaker_name"));
    }

    [Fact]
    public void Provisional_metadata_is_open_until_stopped()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 16, 15, 13, 40));
        rec.WriteMetadata(meta);
        Assert.True(rec.ReadMetadata()!.IsOpen);

        meta.Stop(new DateTime(2026, 10, 16, 15, 28, 52), 912.4, new Dictionary<string, string> { ["combined"] = "x.wav" });
        rec.WriteMetadata(meta);
        var back = rec.ReadMetadata()!;
        Assert.False(back.IsOpen);
        Assert.Equal(912.4, back.Duration);
        Assert.Equal("2026-10-16T15:13:40.000000", back.Node["started_at"]!.GetValue<string>());
    }

    [Fact]
    public void Audio_path_survives_a_moved_recordings_folder()
    {
        var rec = new RecordingFolder(dir);
        File.WriteAllText(Path.Combine(dir, "combined_audio.mp3"), "");
        var meta = RecordingMetadata.Start(rec, DateTime.Now);
        meta.Stop(DateTime.Now, 1, new Dictionary<string, string> { ["combined"] = @"Z:\old\place\combined_audio.mp3" });
        rec.WriteMetadata(meta);

        Assert.Equal(Path.Combine(dir, "combined_audio.mp3"), rec.AudioPath("combined"));
    }

    [Fact]
    public void Audio_path_falls_back_to_default_names_without_metadata()
    {
        File.WriteAllText(Path.Combine(dir, "mic_audio.wav"), "");
        Assert.Equal(Path.Combine(dir, "mic_audio.wav"), new RecordingFolder(dir).AudioPath("mic"));
        Assert.Null(new RecordingFolder(dir).AudioPath("system"));
    }

    [Fact]
    public void Unreadable_files_read_as_missing()
    {
        File.WriteAllText(Path.Combine(dir, RecordingFolder.TranscriptFile), "{not json");
        File.WriteAllText(Path.Combine(dir, RecordingFolder.SpeakerNamesFile), "[1, 2]");
        var rec = new RecordingFolder(dir);
        Assert.Null(rec.ReadTranscript());
        Assert.Empty(rec.ReadSpeakerNames());
        Assert.Null(rec.ReadMetadata());
    }

    [Fact]
    public void Atomic_write_leaves_no_temp_file()
    {
        var rec = new RecordingFolder(dir);
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Érica" });
        Assert.Equal("Érica", rec.ReadSpeakerNames()["SPEAKER_00"]);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Contains("Érica", File.ReadAllText(Path.Combine(dir, RecordingFolder.SpeakerNamesFile)));
    }
}
