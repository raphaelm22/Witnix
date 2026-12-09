using Witnix.Core.Recordings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Core.Tests;

/// A meeting paused and continued: one recording made of parts.
public class ContinuedRecordingTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("recording_20261030_100000-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    static readonly Dictionary<string, string> Files = new() { ["combined"] = "combined_audio.wav" };

    [Fact]
    public void A_continued_recording_keeps_its_parts_and_where_each_starts_in_the_audio()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 30, 10, 20, 0), 1200, Files);
        Assert.Single(meta.Parts); // never continued: one part, from started_at/stopped_at
        Assert.Null(meta.TranscribeFrom);

        meta.BeginPart(new DateTime(2026, 10, 30, 10, 32, 0), 1200);
        rec.WriteMetadata(meta);
        var recording = rec.ReadMetadata()!;
        Assert.True(recording.IsContinuing);
        Assert.True(recording.IsOpen); // being recorded again
        Assert.Equal(new DateTime(2026, 10, 30, 10, 20, 0), recording.StoppedAt); // what the Python app sees until it stops

        recording.EndPart(new DateTime(2026, 10, 30, 10, 47, 0), 900, Files);
        rec.WriteMetadata(recording);
        var back = rec.ReadMetadata()!;
        Assert.False(back.IsOpen);
        Assert.Equal(2100, back.Duration);
        Assert.Equal(new DateTime(2026, 10, 30, 10, 47, 0), back.StoppedAt);
        Assert.Equal([0, 1200], back.Parts.Select(p => p.Offset));
        Assert.Equal([1200.0, 900.0], back.Parts.Select(p => p.Duration!.Value));
        Assert.Equal(new DateTime(2026, 10, 30, 10, 20, 0), back.Parts[0].StoppedAt);
        Assert.Equal(1200, back.TranscribeFrom); // only the new part is left to transcribe
    }

    [Fact]
    public void A_recording_paused_twice_is_three_parts_back_to_back()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 30, 10, 40, 0), 1500, Files);
        meta.SplitLastPart([
            (new DateTime(2026, 10, 30, 10, 0, 0), new DateTime(2026, 10, 30, 10, 10, 0), 0),
            (new DateTime(2026, 10, 30, 10, 15, 0), new DateTime(2026, 10, 30, 10, 25, 0), 600),
            (new DateTime(2026, 10, 30, 10, 35, 0), null, 1200),
        ]);
        rec.WriteMetadata(meta);
        var back = rec.ReadMetadata()!;
        Assert.Equal([0, 600, 1200], back.Parts.Select(p => p.Offset));
        Assert.Equal([600.0, 600.0, 300.0], back.Parts.Select(p => p.Duration!.Value));
        Assert.Equal(new DateTime(2026, 10, 30, 10, 40, 0), back.Parts[^1].StoppedAt); // the last runs to the stop
        Assert.Equal(new DateTime(2026, 10, 30, 10, 25, 0), back.Parts[1].StoppedAt);
        Assert.False(back.IsOpen);
        Assert.Null(back.TranscribeFrom); // nothing transcribed yet: all of it
        Assert.Equal(1500, back.Duration);
    }

    [Fact]
    public void A_continued_part_paused_once_becomes_two_after_the_earlier_audio()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 30, 10, 20, 0), 1200, Files);
        meta.BeginPart(new DateTime(2026, 10, 30, 10, 30, 0), 1200);
        meta.EndPart(new DateTime(2026, 10, 30, 10, 50, 0), 900, Files);
        meta.SplitLastPart([
            (new DateTime(2026, 10, 30, 10, 30, 0), new DateTime(2026, 10, 30, 10, 35, 0), 0),
            (new DateTime(2026, 10, 30, 10, 40, 0), null, 300),
        ]);
        Assert.Equal([0, 1200, 1500], meta.Parts.Select(p => p.Offset));
        Assert.Equal([1200.0, 300.0, 600.0], meta.Parts.Select(p => p.Duration!.Value));
        Assert.Equal(1200, meta.TranscribeFrom); // still from where the continued part began
    }

    [Fact]
    public void Two_parts_before_the_transcription_ran_wait_from_the_first_of_them()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 30, 10, 20, 0), 1200, Files);
        meta.BeginPart(new DateTime(2026, 10, 30, 10, 30, 0), 1200);
        meta.EndPart(new DateTime(2026, 10, 30, 10, 40, 0), 600, Files);
        meta.BeginPart(new DateTime(2026, 10, 30, 10, 50, 0), 1800);
        meta.EndPart(new DateTime(2026, 10, 30, 11, 0, 0), 600, Files);
        Assert.Equal(3, meta.Parts.Count);
        Assert.Equal(1200, meta.TranscribeFrom);
    }

    [Fact]
    public void A_part_too_short_to_keep_leaves_the_recording_as_it_was()
    {
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 30, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 30, 10, 20, 0), 1200, Files);
        meta.BeginPart(new DateTime(2026, 10, 30, 10, 32, 0), 1200);
        meta.DropPart();
        Assert.False(meta.IsOpen);
        Assert.Single(meta.Parts);
        Assert.Null(meta.Node["parts"]);
    }

    static double[] Voice(params double[] v) => v;

    [Fact]
    public void The_new_part_speakers_take_the_labels_of_the_same_voices_and_new_ones_get_free_labels()
    {
        var earlier = new Dictionary<string, double[]> { ["SPEAKER_00"] = Voice(1, 0, 0), ["SPEAKER_01"] = Voice(0, 1, 0) };
        // the part's own diarization numbers them its way
        var part = new Dictionary<string, double[]> { ["SPEAKER_00"] = Voice(0.1, 0.95, 0), ["SPEAKER_01"] = Voice(0, 0, 1), ["SPEAKER_02"] = Voice(0.97, 0.05, 0) };

        var map = PartSpeakers.ByVoice(earlier, part, ["SPEAKER_00", "SPEAKER_01"]);

        Assert.Equal("SPEAKER_01", map["SPEAKER_00"]);
        Assert.Equal("SPEAKER_00", map["SPEAKER_02"]);
        Assert.Equal("SPEAKER_02", map["SPEAKER_01"]); // someone who was not there before
        var merged = PartSpeakers.Merge(earlier, part, map);
        Assert.Equal(3, merged.Count);
        Assert.Equal(1, VoiceMatching.Dot(merged["SPEAKER_00"], merged["SPEAKER_00"]), 6); // the mean, unit length
    }

    [Fact]
    public void Without_the_earlier_voices_the_labels_follow_who_spoke_the_same_earlier_speech()
    {
        var spoken = new[] { ("SPEAKER_00", "SPEAKER_01", 30.0), ("SPEAKER_01", "SPEAKER_00", 20.0), ("SPEAKER_00", "SPEAKER_00", 2.0) };
        var map = PartSpeakers.ByOverlap(spoken, ["SPEAKER_00", "SPEAKER_01", "SPEAKER_02", "Unknown"], ["SPEAKER_00", "SPEAKER_01"]);
        Assert.Equal("SPEAKER_00", map["SPEAKER_01"]);
        Assert.Equal("SPEAKER_01", map["SPEAKER_00"]);
        Assert.Equal("SPEAKER_02", map["SPEAKER_02"]);
        Assert.Equal("Unknown", map["Unknown"]);
    }
}
