using System.Text.Json.Serialization;

namespace Witnix.Core.Ai;

/// Whether a prompt runs when a meeting's transcription ends.
public enum AiWhen
{
    [JsonStringEnumMemberName("never")] Never,
    [JsonStringEnumMemberName("ask")] Ask,
    [JsonStringEnumMemberName("always")] Always,
}

public sealed class AiPrompt
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class AiSettings
{
    public AiWhen When { get; set; } = AiWhen.Never;
    /// An AiTools id; empty, the first one installed.
    public string Tool { get; set; } = "";
    /// Null until the app saves them: it offers its built-in ones, in its language.
    public List<AiPrompt>? Prompts { get; set; }
    public string DefaultPrompt { get; set; } = "";
}
