using System.Text.Json.Nodes;
using Witnix.Core.Recordings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Contract.Tests;

/// Reads a real TalkTrack recordings folder, written by the Python app, and checks every file
/// round-trips unchanged. Local only: set WITNIX_RECORDINGS to the folder. Nothing from it is
/// copied into the repository; writes go to a temp copy.
public class RealRecordingsTests
{
    static readonly string? Root = Environment.GetEnvironmentVariable("WITNIX_RECORDINGS");

    [Fact]
    public void Every_recording_reads_and_round_trips_unchanged()
    {
        if (Root is null || !Directory.Exists(Root)) Assert.Skip("set WITNIX_RECORDINGS to a recordings folder");
        var dirs = Directory.GetDirectories(Root, RecordingFolder.Prefix + "*");
        Assert.NotEmpty(dirs);

        var tmp = Directory.CreateTempSubdirectory("tt-real-").FullName;
        try
        {
            var transcripts = 0;
            foreach (var dir in dirs)
            {
                var rec = new RecordingFolder(dir);
                var copy = new RecordingFolder(Directory.CreateDirectory(Path.Combine(tmp, rec.Name)).FullName);

                if (File.Exists(rec.PathOf(RecordingFolder.MetadataFile)))
                {
                    var meta = rec.ReadMetadata();
                    Assert.NotNull(meta);
                    Assert.NotNull(meta.StartedAt);
                    copy.WriteMetadata(meta);
                    AssertSameJson(rec.PathOf(RecordingFolder.MetadataFile), copy.PathOf(RecordingFolder.MetadataFile));
                    if (!meta.Recovered && !meta.IsOpen) Assert.NotNull(rec.AudioPath("combined") ?? rec.AudioPath("mic") ?? rec.AudioPath("system"));
                }
                if (File.Exists(rec.PathOf(RecordingFolder.TranscriptFile)))
                {
                    var t = rec.ReadTranscript();
                    Assert.NotNull(t);
                    Assert.All(t.Segments, s => Assert.True(s.End >= s.Start, $"{rec.Name}: segment ends before it starts"));
                    copy.WriteTranscript(t);
                    AssertSameJson(rec.PathOf(RecordingFolder.TranscriptFile), copy.PathOf(RecordingFolder.TranscriptFile));
                    transcripts++;
                }
                if (File.Exists(rec.PathOf(RecordingVoices.EmbeddingsFile)))
                    Assert.All(RecordingVoices.LoadEmbeddings(rec).Values, v => Assert.Equal(256, v.Length));
                rec.ReadSpeakerNames();
                RecordingVoices.LoadMatches(rec);
            }
            Assert.True(transcripts > 0, "no transcript.json found");
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void Real_voice_profiles_load_and_match_themselves()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".talktrack", "voice_profiles.json");
        if (Root is null || !File.Exists(path)) Assert.Skip("set WITNIX_RECORDINGS and have ~/.talktrack/voice_profiles.json");
        var store = new VoiceProfileStore(path); // read only: nothing here writes
        var profiles = store.Profiles();
        Assert.NotEmpty(profiles);
        // a profile matched against itself is a perfect, one-to-one match
        var self = VoiceMatching.MatchSpeakers(profiles, profiles);
        Assert.Equal(profiles.Count, self.Count);
        Assert.All(self, kv => Assert.Equal(kv.Key, kv.Value.Name));
    }

    static void AssertSameJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(expected)), JsonNode.Parse(File.ReadAllText(actual))),
            $"{Path.GetFileName(Path.GetDirectoryName(expected))}/{Path.GetFileName(expected)} changed on round trip");
}
