using System.Text.Json.Serialization;
using Witnix.Core.Settings;

namespace Witnix.Core.IO;

/// JSON for this app's own files, generated at compile time: the UI and the Host are compiled
/// ahead of time (NativeAOT), where reflection-based serialization is not available.
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class CoreJson : JsonSerializerContext;
