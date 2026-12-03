namespace Witnix.Core.VoiceProfiles;

/// Who is who across the parts of a continued meeting. Each part is diarized on its own, so
/// its SPEAKER_00 need not be the earlier SPEAKER_00: its speakers are matched to the ones
/// already in the recording, and those not matched get labels not used yet. Names and "me"
/// are kept by label, so a matched speaker keeps the name given in the earlier part.
public static class PartSpeakers
{
    /// Below this, a voice is someone new. Lower than the profile match: in one meeting the
    /// microphone, the room and the call are the same, and a wrong merge is fixed by renaming.
    public const double SameSpeakerThreshold = 0.6;

    /// The new part's label → the recording's, by voice: one to one, most similar first.
    public static Dictionary<string, string> ByVoice(
        IReadOnlyDictionary<string, double[]> earlier, IReadOnlyDictionary<string, double[]> part, IEnumerable<string> usedLabels)
    {
        var known = earlier.Where(kv => VoiceMatching.Clean(kv.Value) is not null)
            .ToDictionary(kv => kv.Key, kv => VoiceMatching.Unit(VoiceMatching.Clean(kv.Value)!), StringComparer.Ordinal);
        var matches = VoiceMatching.MatchSpeakers(part, known, SameSpeakerThreshold);
        return Complete(part.Keys, matches.ToDictionary(kv => kv.Key, kv => kv.Value.Name, StringComparer.Ordinal), usedLabels.Concat(earlier.Keys));
    }

    /// Without the earlier voices (voice profiles off, so none were kept), the whole meeting is
    /// diarized again: each new label is the earlier one it shares the most speech with.
    /// Spoken: per earlier segment, its earlier label, its new label, and its length.
    public static Dictionary<string, string> ByOverlap(IEnumerable<(string Earlier, string New, double Seconds)> spoken, IEnumerable<string> newLabels, IEnumerable<string> usedLabels)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var pairs = spoken.Where(s => s.Earlier.Length > 0 && s.Earlier != "Unknown" && s.New != "Unknown")
            .GroupBy(s => (s.New, s.Earlier)).Select(g => (g.Key.New, g.Key.Earlier, Seconds: g.Sum(s => s.Seconds)));
        foreach (var (n, e, _) in pairs.OrderByDescending(p => p.Seconds))
        {
            if (map.ContainsKey(n) || taken.Contains(e)) continue;
            map[n] = e;
            taken.Add(e);
        }
        return Complete(newLabels, map, usedLabels);
    }

    // the unmatched get SPEAKER_NN labels nobody has; "Unknown" stays
    static Dictionary<string, string> Complete(IEnumerable<string> labels, Dictionary<string, string> map, IEnumerable<string> usedLabels)
    {
        var used = new HashSet<string>(usedLabels.Concat(map.Values), StringComparer.Ordinal);
        var next = 0;
        foreach (var label in labels.Order(StringComparer.Ordinal))
        {
            if (map.ContainsKey(label)) continue;
            if (label == "Unknown")
            {
                map[label] = label;
                continue;
            }
            string fresh;
            do fresh = $"SPEAKER_{next++:00}"; while (used.Contains(fresh));
            map[label] = fresh;
            used.Add(fresh);
        }
        return map;
    }

    /// The recording's voices after the part: one voice heard in both is the mean of the two,
    /// a new one is added. Labels are the recording's.
    public static Dictionary<string, double[]> Merge(IReadOnlyDictionary<string, double[]> earlier, IReadOnlyDictionary<string, double[]> part, IReadOnlyDictionary<string, string> map)
    {
        var merged = earlier.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var (label, vector) in part)
        {
            if (VoiceMatching.Clean(vector) is not { } vec || !map.TryGetValue(label, out var to)) continue;
            merged[to] = merged.TryGetValue(to, out var had) && VoiceMatching.Clean(had) is { } h && h.Length == vec.Length
                ? VoiceMatching.Unit(VoiceMatching.Unit(h).Zip(VoiceMatching.Unit(vec), (a, b) => a + b).ToArray())
                : vec;
        }
        return merged;
    }
}
