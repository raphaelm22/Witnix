using Witnix.Core.VoiceProfiles;

namespace Witnix.Core.Tests;

/// The rules that cost the most when broken. Full agreement with the Python app is checked by
/// the parity fixtures in Witnix.Contract.Tests.
public class VoiceProfileTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-voice-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    // a unit vector at the given cosine from the profile [1, 0]
    static double[] At(double cosine) => [cosine, Math.Sqrt(1 - cosine * cosine)];

    [Theory]
    [InlineData(0.605)]
    [InlineData(0.627)] // auto-filled someone who was not in the meeting at the old 0.6
    [InlineData(0.631)]
    [InlineData(0.7)]
    public void Different_people_seen_in_real_meetings_stay_unnamed(double cosine)
    {
        var m = VoiceMatching.MatchSpeakers(new Dictionary<string, double[]> { ["S"] = At(cosine) },
            new Dictionary<string, double[]> { ["Ana"] = [1, 0] });
        Assert.Empty(m);
    }

    [Theory]
    [InlineData(0.849)]
    [InlineData(0.857)]
    [InlineData(0.908)]
    [InlineData(0.95)]
    public void Same_person_in_another_meeting_is_recognised(double cosine)
    {
        var m = VoiceMatching.MatchSpeakers(new Dictionary<string, double[]> { ["S"] = At(cosine) },
            new Dictionary<string, double[]> { ["Ana"] = [1, 0] });
        Assert.Equal("Ana", m["S"].Name);
    }

    [Fact]
    public void Untouched_auto_fill_never_trains()
    {
        var trained = VoiceMatching.TrainedNames(
            new Dictionary<string, string> { ["A"] = "Ana", ["B"] = "Bruno", ["C"] = "  " },
            new Dictionary<string, Match> { ["A"] = new("Ana", 0.9) });
        Assert.Equal(["B"], trained.Keys);
    }

    [Fact]
    public void Two_store_instances_never_overwrite_each_other()
    {
        var path = Path.Combine(dir, "voice_profiles.json");
        var a = new VoiceProfileStore(path);
        var b = new VoiceProfileStore(path);
        a.SetRecording("r1", new Dictionary<string, (string, double[])> { ["S"] = ("Ana", [1.0, 0]) });
        b.SetRecording("r2", new Dictionary<string, (string, double[])> { ["S"] = ("Bruno", [0, 1.0]) });
        Assert.Equal(["Ana", "Bruno"], a.Profiles().Keys.Order());
    }

    [Fact]
    public void Corrupt_store_is_backed_up_not_crashing()
    {
        var path = Path.Combine(dir, "voice_profiles.json");
        File.WriteAllText(path, "{oops");
        Assert.Empty(new VoiceProfileStore(path).Profiles());
        Assert.True(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Zero_and_non_finite_vectors_never_match()
    {
        Assert.Null(VoiceMatching.Clean([0, 0]));
        Assert.Null(VoiceMatching.Clean([double.NaN, 1]));
        Assert.Null(VoiceMatching.Clean([]));
    }
}
