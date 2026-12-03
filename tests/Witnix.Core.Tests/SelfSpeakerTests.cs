using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class SelfSpeakerTests
{
    static readonly (double, double)[] Segments = [(0, 4), (4, 10), (10, 12), (12, 20), (20, 21)];

    [Fact]
    public void Me_is_the_speaker_heard_mostly_on_the_microphone()
    {
        string[] labels = ["SPEAKER_00", "SPEAKER_01", "SPEAKER_00", "SPEAKER_01", "SPEAKER_01"];
        bool[] fromMic = [false, true, false, true, false]; // a short echo on the system track does not matter
        Assert.Equal("SPEAKER_01", SelfSpeaker.Pick(Segments, labels, fromMic));
    }

    [Fact]
    public void Nobody_stands_out_when_everyone_is_on_the_microphone()
    {
        string[] labels = ["SPEAKER_00", "SPEAKER_01", "SPEAKER_00", "SPEAKER_01", "Unknown"];
        Assert.Null(SelfSpeaker.Pick(Segments, labels, [true, true, true, true, true]));
        Assert.Null(SelfSpeaker.Pick(Segments, labels, [false, false, false, false, false]));
    }

    [Fact]
    public void The_answer_is_saved_even_when_it_is_nobody()
    {
        var dir = Directory.CreateTempSubdirectory("tt-self-").FullName;
        try
        {
            var rec = new RecordingFolder(dir);
            Assert.Equal((false, null), SelfSpeaker.Read(rec));
            SelfSpeaker.Write(rec, null);
            Assert.Equal((true, null), SelfSpeaker.Read(rec));
            SelfSpeaker.Write(rec, "SPEAKER_02");
            Assert.Equal((true, "SPEAKER_02"), SelfSpeaker.Read(rec));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
