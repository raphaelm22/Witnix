using System.Text.Json.Nodes;
using Witnix.Core.Recordings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Contract.Tests;

/// Replays scenarios recorded from the Python app's own voice_profiles.py
/// (tools/fixtures/gen_voice_fixtures.py) against the .NET port. Both apps share
/// voice_profiles.json, so they must agree on matches, profiles and what trains.
public class VoiceProfileParityTests : IDisposable
{
    const double Tolerance = 1e-6; // embeddings are stored rounded to 6 decimals

    static readonly JsonObject Fixtures = (JsonObject)JsonNode.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "voice_profiles.json")))!;

    readonly string tmp = Directory.CreateTempSubdirectory("tt-parity-").FullName;

    public void Dispose() => Directory.Delete(tmp, recursive: true);

    public static TheoryData<int> MatchCases() => Cases("match_speakers");
    public static TheoryData<int> StoreCases() => Cases("store");
    public static TheoryData<int> ApplyCases() => Cases("apply");

    [Theory]
    [MemberData(nameof(MatchCases))]
    public void MatchSpeakers_agrees_with_python(int i)
    {
        var c = Case("match_speakers", i);
        var got = VoiceMatching.MatchSpeakers(Vectors(c["embeddings"]), Vectors(c["profiles"]),
            c["threshold"]!.GetValue<double>(), c["exclude"]!.AsArray().Select(n => n!.GetValue<string>()));
        AssertMatches(c["expected"]!.AsObject(), got);
    }

    [Theory]
    [MemberData(nameof(StoreCases))]
    public void Store_operations_agree_with_python(int i)
    {
        var c = Case("store", i);
        var store = new VoiceProfileStore(Path.Combine(tmp, "store.json"));
        foreach (var op in c["ops"]!.AsArray().Select(o => o!.AsObject()))
        {
            if (op["op"]!.GetValue<string>() == "delete")
            {
                store.DeleteProfile(op["name"]!.GetValue<string>());
                continue;
            }
            var named = op["named"]!.AsObject().ToDictionary(
                kv => kv.Key,
                kv => (kv.Value![0]!.GetValue<string>(), Vector(kv.Value![1])));
            var changed = store.SetRecording(op["recording"]!.GetValue<string>(), named, op["model"]!.GetValue<string>());
            Assert.Equal(op["changed"]!.GetValue<bool>(), changed);
        }
        AssertVectors(Vectors(c["profiles"]), store.Profiles());
        var summary = c["summary"]!.AsArray().Select(s => (s![0]!.GetValue<string>(), s[1]!.GetValue<int>())).ToList();
        Assert.Equal(summary, store.Summary());
    }

    [Theory]
    [MemberData(nameof(ApplyCases))]
    public void Apply_and_train_agree_with_python(int i)
    {
        var c = Case("apply", i);
        var storePath = Path.Combine(tmp, "profiles.json");
        File.WriteAllText(storePath, c["seed_store"]!.ToJsonString());
        var store = new VoiceProfileStore(storePath);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(tmp, c["recording"]!.GetValue<string>())).FullName);
        var previous = c["previous_matches"]!.AsObject();
        if (previous.Count > 0)
            RecordingVoices.SaveMatches(rec, previous.ToDictionary(kv => kv.Key,
                kv => new Match(kv.Value!["name"]!.GetValue<string>(), kv.Value!["score"]!.GetValue<double>())));

        var (names, matches) = RecordingVoices.ApplyToRecording(rec, Vectors(c["embeddings"]), Strings(c["speaker_names"]), store);

        Assert.Equal(Strings(c["expected_names"]).OrderBy(kv => kv.Key), names.OrderBy(kv => kv.Key));
        AssertMatches(c["expected_matches"]!.AsObject(), matches);
        AssertStore(c["store_after_apply"]!.AsObject(), storePath);

        var trained = RecordingVoices.TrainFromNames(rec, Strings(c["edit"]), store);
        Assert.Equal(c["trained"]!.GetValue<bool>(), trained);
        AssertStore(c["store_after_edit"]!.AsObject(), storePath);
    }

    static void AssertMatches(JsonObject expected, Dictionary<string, Match> got)
    {
        Assert.Equal(expected.Select(kv => kv.Key).Order(StringComparer.Ordinal), got.Keys.Order(StringComparer.Ordinal));
        foreach (var (label, e) in expected)
        {
            Assert.Equal(e!["name"]!.GetValue<string>(), got[label].Name);
            Assert.Equal(e["score"]!.GetValue<double>(), got[label].Score, 9);
        }
    }

    static void AssertStore(JsonObject expected, string path)
    {
        var got = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(expected["version"]!.GetValue<int>(), got["version"]!.GetValue<int>());
        var e = expected["contributions"]!.AsArray();
        var g = got["contributions"]!.AsArray();
        Assert.Equal(e.Count, g.Count);
        for (var k = 0; k < e.Count; k++)
        {
            foreach (var key in new[] { "recording", "speaker", "name", "model" })
                Assert.Equal(e[k]![key]!.GetValue<string>(), g[k]![key]!.GetValue<string>());
            var ev = Vector(e[k]!["embedding"]);
            var gv = Vector(g[k]!["embedding"]);
            Assert.Equal(ev.Length, gv.Length);
            for (var j = 0; j < ev.Length; j++) Assert.True(Math.Abs(ev[j] - gv[j]) <= Tolerance, $"embedding[{j}] {ev[j]} vs {gv[j]}");
        }
    }

    static void AssertVectors(Dictionary<string, double[]> expected, Dictionary<string, double[]> got)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), got.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, v) in expected)
            for (var j = 0; j < v.Length; j++) Assert.True(Math.Abs(v[j] - got[name][j]) <= Tolerance);
    }

    static TheoryData<int> Cases(string kind)
    {
        var data = new TheoryData<int>();
        for (var i = 0; i < Fixtures[kind]!.AsArray().Count; i++) data.Add(i);
        return data;
    }

    static JsonObject Case(string kind, int i) => Fixtures[kind]![i]!.AsObject();

    static double[] Vector(JsonNode? n) => n!.AsArray().Select(x => x!.GetValue<double>()).ToArray();

    static Dictionary<string, double[]> Vectors(JsonNode? n) =>
        n!.AsObject().ToDictionary(kv => kv.Key, kv => Vector(kv.Value), StringComparer.Ordinal);

    static Dictionary<string, string> Strings(JsonNode? n) =>
        n!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.Ordinal);
}
