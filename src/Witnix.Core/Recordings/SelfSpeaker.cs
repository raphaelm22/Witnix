using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Core.Recordings;

/// Which speaker is the person recording: the one whose speech comes mostly from the microphone
/// track, not the system audio. The transcript shows them as "me". Kept in self_speaker.json,
/// a file of this app only (the Python app ignores it).
public static class SelfSpeaker
{
    public const string File = "self_speaker.json";

    /// A speaker is "me" when at least this share of their speech is louder on the microphone.
    public const double MinMicShare = 0.6;

    /// The label of "me", or null when no speaker stands out: a recording with only the
    /// microphone (everyone in the room is on it), or only the system audio.
    /// labels: each segment's speaker; fromMic: whether the microphone was louder over it.
    public static string? Pick(IReadOnlyList<(double Start, double End)> segments, IReadOnlyList<string> labels, IReadOnlyList<bool> fromMic)
    {
        var mic = new Dictionary<string, double>(StringComparer.Ordinal);
        var total = new Dictionary<string, double>(StringComparer.Ordinal);
        for (var i = 0; i < segments.Count; i++)
        {
            var label = labels[i];
            if (label.Length == 0 || label == "Unknown") continue;
            var length = Math.Max(0, segments[i].End - segments[i].Start);
            total[label] = total.GetValueOrDefault(label) + length;
            if (fromMic[i]) mic[label] = mic.GetValueOrDefault(label) + length;
        }
        var candidates = total.Where(kv => kv.Value > 0 && mic.GetValueOrDefault(kv.Key) / kv.Value >= MinMicShare).Select(kv => kv.Key).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    /// (computed, label): computed is false when the file does not exist yet.
    public static (bool Computed, string? Speaker) Read(RecordingFolder rec, bool retry = false) =>
        JsonFile.TryRead(rec.PathOf(File), retry) is JsonObject o
            ? (true, o["speaker"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
            : (false, null);

    public static void Write(RecordingFolder rec, string? speaker) =>
        JsonFile.Write(rec.PathOf(File), new JsonObject { ["speaker"] = speaker });
}
