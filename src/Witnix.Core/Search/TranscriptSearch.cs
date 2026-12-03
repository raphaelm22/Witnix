using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Core.Search;

public sealed record SearchHit(string RecordingDirectory, int SegmentIndex, double Start, string Text, double Score);

/// Search across recordings, as the Python app's search_index: text (ignoring case and accents)
/// or semantic (cosine over sentence embeddings, the top 20 above 0.3).
public static class TranscriptSearch
{
    public const int SemanticTop = 20;
    public const double SemanticMinScore = 0.3;

    public static List<SearchHit> Text(IEnumerable<string> recordingDirs, string query, int max = 200)
    {
        var q = Fold(query.Trim());
        var hits = new List<SearchHit>();
        if (q.Length == 0) return hits;
        foreach (var dir in recordingDirs)
        {
            var t = new RecordingFolder(dir).ReadTranscript();
            if (t is null) continue;
            var segs = t.Segments;
            for (var i = 0; i < segs.Count && hits.Count < max; i++)
                if (Fold(segs[i].Text).Contains(q, StringComparison.Ordinal))
                    hits.Add(new SearchHit(dir, i, segs[i].Start, segs[i].Text, 1));
        }
        return hits;
    }

    /// Lowercase without accents, so "reuniao" finds "reunião".
    public static string Fold(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }

    public static List<SearchHit> Semantic(IEnumerable<(string Dir, int Index, double Start, string Text, float[] Vector)> segments, float[] query) =>
        segments.Select(s => new SearchHit(s.Dir, s.Index, s.Start, s.Text, Dot(s.Vector, query)))
            .Where(h => h.Score > SemanticMinScore)
            .OrderByDescending(h => h.Score)
            .Take(SemanticTop)
            .ToList();

    static double Dot(float[] a, float[] b)
    {
        double s = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) s += a[i] * b[i];
        return s;
    }
}

/// A recording's segment embeddings for semantic search, in embeddings.dotnet.npz: separate from
/// the Python app's embeddings.npz, so neither app invalidates the other's cache. Keyed by the
/// SHA-1 of each segment's text, so an edited segment is embedded again and nothing else is.
/// The whole file is dropped when the model differs (never mix vectors across models).
public static class EmbeddingCache
{
    public const string FileName = "embeddings.dotnet.npz";

    public static Dictionary<string, float[]> Load(RecordingFolder rec, string modelId)
    {
        var path = rec.PathOf(FileName);
        try
        {
            var z = Npz.Read(path);
            if (z["model"].Strings?.FirstOrDefault() != modelId) return [];
            var hashes = z["hashes"].Strings!;
            var v = z["vectors"];
            var dim = v.Shape[1];
            var result = new Dictionary<string, float[]>(StringComparer.Ordinal);
            for (var i = 0; i < hashes.Length; i++)
                result[hashes[i]] = v.Numbers!.Skip(i * dim).Take(dim).Select(x => (float)x).ToArray();
            return result;
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException or KeyNotFoundException or IOException)
        {
            return [];
        }
    }

    public static void Save(RecordingFolder rec, string modelId, IReadOnlyDictionary<string, float[]> vectors)
    {
        var keys = vectors.Keys.ToArray();
        Npz.Write(rec.PathOf(FileName), new Dictionary<string, object>
        {
            ["model"] = modelId,
            ["hashes"] = keys,
            ["vectors"] = keys.Select(k => vectors[k]).ToArray(),
        });
    }

    public static string Hash(string text) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(text)));
}
