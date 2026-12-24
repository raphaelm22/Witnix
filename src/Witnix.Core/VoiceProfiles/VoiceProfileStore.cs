using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Core.VoiceProfiles;

/// ~/.talktrack/voice_profiles.json, shared with the Python app:
/// {version: 1, contributions: [{recording, speaker, name, model, embedding}]}.
///
/// Stores contributions, not averages: one entry per (recording, speaker) the user named; a
/// profile is the mean of its contributions' unit vectors. That makes every update idempotent,
/// moves a voice when it is renamed and drops it cleanly. The file is re-read on every call,
/// so another instance's edits are never overwritten with stale data. A file that cannot be read
/// throws (IOException, UnauthorizedAccessException) and stays as it is: every operation here
/// may, and none of them is for the UI thread. One instance per file writes it: each read and
/// write back happens under its lock.
public sealed class VoiceProfileStore(string path)
{
    const int StoreVersion = 1;

    readonly Lock gate = new();

    public string Path { get; } = path;

    /// Set by tests, to change the file between SetRecording's read and its write.
    internal Action? Saving { get; set; }

    public sealed record Contribution(string Recording, string Speaker, string Name, string Model, double[] Embedding);

    public List<Contribution> Load()
    {
        lock (gate) return ReadFile();
    }

    List<Contribution> ReadFile()
    {
        var node = JsonFile.Read(Path);
        if (node is null)
        {
            if (File.Exists(Path)) JsonFile.BackupCorrupt(Path);
            return [];
        }
        if ((node as JsonObject)?["contributions"] is not JsonArray items)
        {
            JsonFile.BackupCorrupt(Path);
            return [];
        }
        var list = new List<Contribution>();
        foreach (var item in items.OfType<JsonObject>())
            if (Str(item, "recording") is { } r && Str(item, "speaker") is { } s && Str(item, "name") is { } n
                && Str(item, "model") is { } m && VoiceMatching.Clean(Vector(item["embedding"])) is { } e)
                list.Add(new Contribution(r, s, n, m, e));
        return list;
    }

    /// Replaces a recording's contributions with {label: (name, vector)}. Returns true when
    /// anything changed (and was saved).
    public bool SetRecording(string recordingId, IReadOnlyDictionary<string, (string Name, double[] Vector)> namedSpeakers,
        string modelId = VoiceMatching.EmbeddingModelId)
    {
        using var held = gate.EnterScope();
        var contributions = Load();
        var kept = contributions.Where(c => c.Recording != recordingId).ToList();
        var added = new List<Contribution>();
        foreach (var (label, (rawName, vector)) in namedSpeakers.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var name = (rawName ?? "").Trim();
            if (VoiceMatching.Clean(vector) is not { } vec || name.Length == 0) continue;
            added.Add(new Contribution(recordingId, label, name, modelId, vec.Select(x => Math.Round(x, 6)).ToArray()));
        }
        var old = contributions.Where(c => c.Recording == recordingId);
        if (Key(old).SequenceEqual(Key(added))) return false;
        Saving?.Invoke();
        Save([.. kept, .. added]);
        return true;
    }

    /// {name: unit mean vector} over contributions from modelId.
    public Dictionary<string, double[]> Profiles(string modelId = VoiceMatching.EmbeddingModelId)
    {
        var profiles = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var group in Load().Where(c => c.Model == modelId).GroupBy(c => c.Name, StringComparer.Ordinal))
        {
            var vectors = group.Select(c => VoiceMatching.Unit(c.Embedding)).ToList();
            if (vectors.Select(v => v.Length).Distinct().Count() != 1) continue;
            var mean = new double[vectors[0].Length];
            foreach (var v in vectors)
                for (var i = 0; i < mean.Length; i++) mean[i] += v[i];
            for (var i = 0; i < mean.Length; i++) mean[i] /= vectors.Count;
            if (mean.Any(x => x != 0)) profiles[group.Key] = VoiceMatching.Unit(mean);
        }
        return profiles;
    }

    /// [(name, number of recordings)] sorted by name, ignoring case.
    public List<(string Name, int Recordings)> Summary() =>
        Load().GroupBy(c => c.Name, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Select(c => c.Recording).Distinct().Count()))
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void DeleteProfile(string name)
    {
        using var held = gate.EnterScope();
        var contributions = Load();
        var kept = contributions.Where(c => c.Name != name).ToList();
        if (kept.Count != contributions.Count) Save(kept);
    }

    public void Clear()
    {
        lock (gate) Save([]);
    }

    void Save(List<Contribution> contributions)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var items = new JsonArray();
        foreach (var c in contributions)
            items.Add((JsonNode)new JsonObject
            {
                ["recording"] = c.Recording,
                ["speaker"] = c.Speaker,
                ["name"] = c.Name,
                ["model"] = c.Model,
                ["embedding"] = new JsonArray(c.Embedding.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
            });
        JsonFile.Write(Path, new JsonObject { ["version"] = StoreVersion, ["contributions"] = items });
    }

    static IEnumerable<(string, string, string)> Key(IEnumerable<Contribution> cs) =>
        cs.Select(c => (c.Speaker, c.Name, c.Model))
            .OrderBy(k => k.Speaker, StringComparer.Ordinal)
            .ThenBy(k => k.Name, StringComparer.Ordinal)
            .ThenBy(k => k.Model, StringComparer.Ordinal);

    static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static double[]? Vector(JsonNode? node)
    {
        if (node is not JsonArray a) return null;
        var v = new double[a.Count];
        for (var i = 0; i < v.Length; i++)
        {
            if (a[i] is not JsonValue x || !x.TryGetValue<double>(out v[i])) return null;
        }
        return v;
    }
}
