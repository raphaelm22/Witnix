using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Core.Search;

public sealed record SearchHit(string RecordingDirectory, int SegmentIndex, double Start, string Text, double Score);

/// A piece of a text shown with its matches marked.
public sealed record TextPart(string Text, bool Hit);

/// Search across recordings, as the Python app's search_index: text (ignoring case and accents)
/// or semantic (cosine over sentence embeddings, the top 20 above 0.3).
public static class TranscriptSearch
{
    public const int SemanticTop = 20;
    public const double SemanticMinScore = 0.3;

    /// `perRecording` keeps a common word in one meeting from taking every hit. A recording
    /// that cannot be read (held, corrupt, gone) is passed over.
    public static List<SearchHit> Text(IEnumerable<string> recordingDirs, string query, int max = 200,
        int perRecording = int.MaxValue, CancellationToken ct = default)
    {
        var q = Fold(query.Trim());
        var hits = new List<SearchHit>();
        if (q.Length == 0) return hits;
        foreach (var dir in recordingDirs)
        {
            ct.ThrowIfCancellationRequested();
            var found = new List<SearchHit>();
            try
            {
                var segs = new RecordingFolder(dir).ReadTranscript()?.Segments ?? [];
                for (var i = 0; i < segs.Count && found.Count < perRecording && hits.Count + found.Count < max; i++)
                    if (Fold(segs[i].Text).Contains(q, StringComparison.Ordinal))
                        found.Add(new SearchHit(dir, i, segs[i].Start, segs[i].Text, 1));
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or InvalidCastException)
            {
                continue; // JSON that is not a transcript
            }
            hits.AddRange(found);
        }
        return hits;
    }

    /// The text cut where the query is found in it, ignoring case and accents.
    public static List<TextPart> Highlight(string text, string query)
    {
        var parts = new List<TextPart>();
        var at = 0;
        foreach (var (start, length) in Matches(text, query))
        {
            if (start > at) parts.Add(new TextPart(text[at..start], false));
            parts.Add(new TextPart(text.Substring(start, length), true));
            at = start + length;
        }
        if (at < text.Length) parts.Add(new TextPart(text[at..], false));
        return parts;
    }

    /// One line of the text around the first match (or from its start), highlighted.
    public static List<TextPart> Snippet(string text, string query, int before = 30, int length = 110)
    {
        var line = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var first = Matches(line, query).FirstOrDefault();
        var start = Math.Max(0, first.Start - before);
        var end = Math.Min(line.Length, start + Math.Max(length, first.Length + before));
        if (start > 0 && char.IsLowSurrogate(line[start])) start--;
        if (end < line.Length && char.IsLowSurrogate(line[end])) end++;
        return Highlight((start > 0 ? "…" : "") + line[start..end] + (end < line.Length ? "…" : ""), query);
    }

    /// Where the query is in the text as written: folding changes lengths, so each folded
    /// character remembers the one it came from.
    static List<(int Start, int Length)> Matches(string text, string query)
    {
        var found = new List<(int, int)>();
        var q = Fold(query.Trim());
        if (q.Length == 0) return found;
        var folded = new StringBuilder();
        var from = new List<(int Start, int End)>();
        var at = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var next = at + rune.Utf16SequenceLength;
            var f = Fold(rune.ToString());
            // a mark typed on its own belongs to the letter before it
            if (f.Length == 0 && from.Count > 0) from[^1] = (from[^1].Start, next);
            foreach (var c in f)
            {
                folded.Append(c);
                from.Add((at, next));
            }
            at = next;
        }
        var all = folded.ToString();
        for (var i = all.IndexOf(q, StringComparison.Ordinal); i >= 0; i = all.IndexOf(q, i + q.Length, StringComparison.Ordinal))
            found.Add((from[i].Start, from[i + q.Length - 1].End - from[i].Start));
        return found;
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

    /// The best of two sets of hits, as Semantic over both would give: equal scores keep the
    /// order they came in, those of `best` first.
    public static List<SearchHit> Best(IEnumerable<SearchHit> best, IEnumerable<SearchHit> more) =>
        best.Concat(more).OrderByDescending(h => h.Score).Take(SemanticTop).ToList();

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
