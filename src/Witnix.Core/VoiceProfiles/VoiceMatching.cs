namespace Witnix.Core.VoiceProfiles;

/// Port of the Python app's app/transcription/voice_profiles.py matching rules (#128).
public static class VoiceMatching
{
    /// Identifies the vector space the centroids live in. Vectors from another model are never
    /// compared or averaged together. The Python app writes the same id, so profiles are shared.
    public const string EmbeddingModelId = "pyannote/speaker-diarization-community-1";

    /// Minimum cosine similarity to auto-fill a name. Across real meetings the same person scored
    /// 0.849–0.950 and different people up to 0.631; at 0.6 an impostor at 0.627 auto-filled
    /// someone who was not in the meeting. A missed match costs a typed name, a wrong one costs
    /// wrong minutes.
    public const double MatchThreshold = 0.75;

    /// A copy of the vector, or null for empty, zero or non-finite vectors. pyannote pads the
    /// centroid matrix with zero rows for speakers it could not embed; those never match.
    public static double[]? Clean(IReadOnlyList<double>? vector)
    {
        if (vector is null || vector.Count == 0) return null;
        var arr = new double[vector.Count];
        var norm = 0.0;
        for (var i = 0; i < arr.Length; i++)
        {
            var x = vector[i];
            if (!double.IsFinite(x)) return null;
            arr[i] = x;
            norm += x * x;
        }
        return norm == 0 ? null : arr;
    }

    public static double[] Unit(double[] v)
    {
        var norm = Math.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }

    public static double Dot(double[] a, double[] b)
    {
        var s = 0.0;
        for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    /// Assigns profile names to speakers one to one, best similarity first. Names in
    /// excludeNames (already used in the recording) are never assigned.
    public static Dictionary<string, Match> MatchSpeakers(
        IReadOnlyDictionary<string, double[]> embeddings,
        IReadOnlyDictionary<string, double[]> profiles,
        double threshold = MatchThreshold,
        IEnumerable<string>? excludeNames = null)
    {
        var excluded = new HashSet<string>(excludeNames ?? [], StringComparer.Ordinal);
        var candidates = new List<(double Score, string Label, string Name)>();
        foreach (var (label, vector) in embeddings)
        {
            if (Clean(vector) is not { } vec) continue;
            vec = Unit(vec);
            foreach (var (name, profile) in profiles)
            {
                if (excluded.Contains(name) || profile.Length != vec.Length) continue;
                var score = Dot(vec, profile);
                if (score >= threshold) candidates.Add((score, label, name));
            }
        }

        var matches = new Dictionary<string, Match>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        // stable sort, so ties keep insertion order as Python's sorted() does
        foreach (var (score, label, name) in candidates.OrderByDescending(c => c.Score))
        {
            if (matches.ContainsKey(label) || used.Contains(name)) continue;
            matches[label] = new Match(name, score);
            used.Add(name);
        }
        return matches;
    }

    /// The names the user actually gave: blanks and untouched auto-fills are dropped, so a wrong
    /// match never trains a profile.
    public static Dictionary<string, string> TrainedNames(
        IReadOnlyDictionary<string, string> names, IReadOnlyDictionary<string, Match> matches)
    {
        var trained = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (label, raw) in names)
        {
            var name = (raw ?? "").Trim();
            if (name.Length == 0) continue;
            if (matches.TryGetValue(label, out var auto) && auto.Name == name) continue;
            trained[label] = name;
        }
        return trained;
    }
}

public readonly record struct Match(string Name, double Score);
