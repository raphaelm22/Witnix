using System.Text.Json.Nodes;

namespace Witnix.Core.Recordings;

/// transcript.json: {segments: [{start, end, text, speaker, confidence, original_text?,
/// speaker_name?}], language, duration}. Segments are views over the JSON nodes, so unknown
/// fields are kept when the file is written back.
public sealed class Transcript(JsonObject node)
{
    public JsonObject Node { get; } = node;

    public static Transcript Create(string language, double duration) => new(new JsonObject
    {
        ["segments"] = new JsonArray(),
        ["language"] = language,
        ["duration"] = duration,
    });

    public string Language => Node["language"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    public double Duration => Node["duration"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    JsonArray SegmentArray => Node["segments"] as JsonArray ?? (JsonArray)(Node["segments"] = new JsonArray());

    public IReadOnlyList<Segment> Segments =>
        SegmentArray.OfType<JsonObject>().Select(o => new Segment(o)).ToList();

    public Segment Add(double start, double end, string text, string speaker = "", double confidence = 0)
    {
        var o = new JsonObject
        {
            ["start"] = start,
            ["end"] = end,
            ["text"] = text,
            ["speaker"] = speaker,
            ["confidence"] = confidence,
        };
        SegmentArray.Add((JsonNode)o);
        return new Segment(o);
    }

    /// A copy of another transcript's segment, as it is (speaker, corrections and all).
    public void Append(Segment segment) => SegmentArray.Add(segment.Node.DeepClone());

    /// Sets each segment's speaker_name from the recording's names, as the Python app's
    /// to_dict(speaker_names) does: present only for a speaker with a non-empty name.
    public void ApplySpeakerNames(IReadOnlyDictionary<string, string> names)
    {
        foreach (var s in Segments)
            s.SpeakerName = names.TryGetValue(s.Speaker, out var n) && !string.IsNullOrEmpty(n) ? n : null;
    }

    /// transcript.txt, as the Python app writes it: "[HH:MM:SS -> HH:MM:SS] [speaker] text",
    /// the speaker shown by name when it has one.
    public string ToText(IReadOnlyDictionary<string, string> names)
    {
        var lines = Segments.Select(s =>
        {
            var speaker = s.Speaker.Length == 0 ? "" : names.TryGetValue(s.Speaker, out var n) && n.Length > 0 ? n : s.Speaker;
            return $"[{Time(s.Start)} -> {Time(s.End)}] " + (speaker.Length > 0 ? $"[{speaker}] " : "") + s.Text;
        });
        return string.Join("\n", lines);
    }

    static string Time(double seconds)
    {
        var total = (int)seconds;
        return $"{total / 3600:00}:{total / 60 % 60:00}:{total % 60:00}";
    }

    public sealed class Segment(JsonObject node)
    {
        public JsonObject Node { get; } = node;

        public double Start
        {
            get => Num("start");
            set => Node["start"] = value;
        }
        public double End
        {
            get => Num("end");
            set => Node["end"] = value;
        }
        public string Text
        {
            get => Str("text") ?? "";
            set => Node["text"] = value;
        }
        public string Speaker
        {
            get => Str("speaker") ?? "";
            set => Node["speaker"] = value;
        }
        public double Confidence => Num("confidence");

        /// The text before the user's first edit; absent when never edited.
        public string? OriginalText
        {
            get => Str("original_text") is { Length: > 0 } s ? s : null;
            set => Set("original_text", value);
        }

        public string? SpeakerName
        {
            get => Str("speaker_name");
            set => Set("speaker_name", value);
        }

        double Num(string key) => Node[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
        string? Str(string key) => Node[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        void Set(string key, string? value)
        {
            if (string.IsNullOrEmpty(value)) Node.Remove(key);
            else Node[key] = value;
        }
    }
}
