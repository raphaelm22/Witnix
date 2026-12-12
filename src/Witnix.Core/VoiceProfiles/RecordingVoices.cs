using System.Text.Json.Nodes;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Core.VoiceProfiles;

/// The per-recording voice files and the recording-level operations of the Python app's
/// voice_profiles.py: speaker_embeddings.json (label → centroid) and voice_matches.json
/// (label → auto-filled name and score). Only written when voice profiles are enabled, since
/// voice embeddings are biometric data.
public static class RecordingVoices
{
    public const string EmbeddingsFile = "speaker_embeddings.json";
    public const string MatchesFile = "voice_matches.json";

    public static void SaveEmbeddings(RecordingFolder rec, IReadOnlyDictionary<string, double[]> embeddings,
        string modelId = VoiceMatching.EmbeddingModelId)
    {
        var speakers = new JsonObject();
        foreach (var (label, vec) in embeddings)
            speakers[label] = new JsonArray(vec.Select(x => (JsonNode)JsonValue.Create(Math.Round(x, 6))).ToArray());
        JsonFile.Write(rec.PathOf(EmbeddingsFile), new JsonObject { ["model"] = modelId, ["speakers"] = speakers });
    }

    /// {label: vector}; empty when missing, corrupt or from another model.
    public static Dictionary<string, double[]> LoadEmbeddings(RecordingFolder rec, string modelId = VoiceMatching.EmbeddingModelId)
    {
        var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
        if (JsonFile.TryRead(rec.PathOf(EmbeddingsFile), retry: true) is not JsonObject o
            || o["model"] is not JsonValue m || !m.TryGetValue<string>(out var model) || model != modelId
            || o["speakers"] is not JsonObject speakers)
            return result;
        foreach (var (label, node) in speakers)
            if (VoiceMatching.Clean(VoiceProfileStore.Vector(node)) is { } vec)
                result[label] = vec;
        return result;
    }

    public static void SaveMatches(RecordingFolder rec, IReadOnlyDictionary<string, Match> matches)
    {
        var o = new JsonObject();
        foreach (var (label, m) in matches)
            o[label] = new JsonObject { ["name"] = m.Name, ["score"] = Math.Round(m.Score, 3) };
        JsonFile.Write(rec.PathOf(MatchesFile), o);
    }

    public static Dictionary<string, Match> LoadMatches(RecordingFolder rec, bool retry = false)
    {
        var result = new Dictionary<string, Match>(StringComparer.Ordinal);
        if (JsonFile.TryRead(rec.PathOf(MatchesFile), retry) is not JsonObject o) return result;
        foreach (var (label, node) in o)
            if (node is JsonObject e && e["name"] is JsonValue n && n.TryGetValue<string>(out var name))
                result[label] = new Match(name, e["score"] is JsonValue s && s.TryGetValue<double>(out var score) ? score : 0);
        return result;
    }

    /// Stores a freshly diarized recording's centroids and auto-fills known voices. Only
    /// speakers without a name get one, never a name already used in the recording. Names the
    /// user typed on a previous run are kept and train the store; untouched auto-fills from a
    /// previous run are dropped and matched afresh. Returns the new names and the matches.
    /// Throws, with the names and matches untouched, when the store cannot be read; when it
    /// cannot be written after that, trainingFailed gets the error and the names still come.
    public static (Dictionary<string, string> Names, Dictionary<string, Match> Matches) ApplyToRecording(
        RecordingFolder rec, IReadOnlyDictionary<string, double[]> embeddings,
        IReadOnlyDictionary<string, string> speakerNames, VoiceProfileStore store,
        double threshold = VoiceMatching.MatchThreshold, Action<Exception>? trainingFailed = null)
    {
        var previous = LoadMatches(rec, retry: true);
        SaveEmbeddings(rec, embeddings);

        var names = speakerNames
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value)
                         && !(previous.TryGetValue(kv.Key, out var p) && p.Name == kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var unnamed = embeddings.Where(kv => !names.ContainsKey(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var matches = VoiceMatching.MatchSpeakers(unnamed, store.Profiles(), threshold, names.Values);
        SaveMatches(rec, matches);

        var filled = new Dictionary<string, string>(names, StringComparer.Ordinal);
        foreach (var (label, m) in matches) filled[label] = m.Name;

        try
        {
            store.SetRecording(rec.Name, Training(VoiceMatching.TrainedNames(filled, LoadMatches(rec, retry: true)), embeddings));
        }
        catch (Exception e) when (trainingFailed is not null && e is IOException or UnauthorizedAccessException)
        {
            trainingFailed(e);
        }
        return (filled, matches);
    }

    /// Updates the store after the user edits a recording's speaker names.
    public static bool TrainFromNames(RecordingFolder rec, IReadOnlyDictionary<string, string> speakerNames, VoiceProfileStore store)
    {
        var embeddings = LoadEmbeddings(rec);
        if (embeddings.Count == 0) return false;
        return store.SetRecording(rec.Name, Training(VoiceMatching.TrainedNames(speakerNames, LoadMatches(rec, retry: true)), embeddings));
    }

    static Dictionary<string, (string, double[])> Training(Dictionary<string, string> trained, IReadOnlyDictionary<string, double[]> embeddings) =>
        trained.Where(kv => embeddings.ContainsKey(kv.Key))
            .ToDictionary(kv => kv.Key, kv => (kv.Value, embeddings[kv.Key]), StringComparer.Ordinal);
}
