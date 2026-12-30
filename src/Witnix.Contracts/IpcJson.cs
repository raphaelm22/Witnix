using System.Text.Json.Serialization;
using Witnix.Core.Ai;
using Witnix.Core.Search;
using Witnix.Core.Settings;

// the proxies for these contracts are generated here, for the projects that attach to them
[assembly: StreamJsonRpc.ExportRpcContractProxies]

namespace Witnix.Contracts;

/// Every type that crosses the pipes, serialized with code generated at compile time: the UI
/// and the Host are compiled ahead of time (NativeAOT), without reflection-based serialization.
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(HostHello))]
[JsonSerializable(typeof(IReadOnlyList<SegmentEdit>))]
[JsonSerializable(typeof(ClientKind))]
[JsonSerializable(typeof(HostState))]
[JsonSerializable(typeof(AiPrompt))]
[JsonSerializable(typeof(IReadOnlyList<AiToolInfo>))]
[JsonSerializable(typeof(FolderChange))]
[JsonSerializable(typeof(FolderTreeChange))]
[JsonSerializable(typeof(FolderUndo))]
[JsonSerializable(typeof(DeleteResult))]
[JsonSerializable(typeof(AudioDevices))]
[JsonSerializable(typeof(IReadOnlyList<AudioAppInfo>))]
[JsonSerializable(typeof(StartRecording))]
[JsonSerializable(typeof(IReadOnlyList<SearchHit>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, string>))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Gpus))]
[JsonSerializable(typeof(IReadOnlyList<VoiceProfileInfo>))]
[JsonSerializable(typeof(IReadOnlyList<StatusCheck>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(LevelUpdate))]
[JsonSerializable(typeof(AudioTest))]
[JsonSerializable(typeof(LiveUpdate))]
[JsonSerializable(typeof(WorkerHello))]
[JsonSerializable(typeof(ModelsStatus))]
[JsonSerializable(typeof(TranscribeRequest))]
[JsonSerializable(typeof(TranscriptionResult))]
[JsonSerializable(typeof(DiarizeRequest))]
[JsonSerializable(typeof(DiarizationResult))]
[JsonSerializable(typeof(LiveRequest))]
[JsonSerializable(typeof(LiveResult))]
[JsonSerializable(typeof(SimpleDiarizeRequest))]
[JsonSerializable(typeof(EmbedResult))]
[JsonSerializable(typeof(WorkerProgress))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(TokenCheck))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(float))]
// the details of a remote exception, which StreamJsonRpc sends with an error response
[JsonSerializable(typeof(StreamJsonRpc.Protocol.CommonErrorData))]
// the call a cancellation is about: without it no cancellation ever reached the other side
[JsonSerializable(typeof(StreamJsonRpc.RequestId))]
public sealed partial class IpcJson : JsonSerializerContext;
