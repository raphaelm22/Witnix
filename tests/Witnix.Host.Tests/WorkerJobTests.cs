using Witnix.Core.Settings;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// The real Worker, over its pipe, on a real meeting: model download into an empty profile,
/// transcription and diarization with progress events. Local only (network, gated PLDA in the
/// Hugging Face cache, private audio):
///   WITNIX_REAL_MEETING  a recording folder with combined_audio.wav
///   WITNIX_POC           the PoC folder, for the speaker embedder (not published yet)
public class WorkerJobTests
{
    [Fact]
    public async Task Worker_downloads_models_transcribes_and_diarizes()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var poc = Environment.GetEnvironmentVariable("WITNIX_POC");
        if (meeting is null || poc is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC");
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("tt-home-").FullName;
        try
        {
            var models = Path.Combine(home, ".witnix", "models");
            Directory.CreateDirectory(models);
            File.Copy(Path.Combine(poc, "models", "wespeaker-chunk-embedder.onnx"), Path.Combine(models, "wespeaker-chunk-embedder.onnx"));

            await using var sup = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")), "--home", home);
            await sup.StartAsync(ct);
            var api = sup.Api!;
            var events = new List<WorkerProgress>();
            api.Progress += (_, p) => { lock (events) events.Add(p); };

            var before = await api.GetModelsStatusAsync(Device.Gpu, null, TranscriptionEngine.Whisper, null, ct);
            Assert.False(before.Models.Single(m => m.Name == "segmentation").Present);

            var after = await api.EnsureModelsAsync(diarization: true, huggingFaceToken: null, Device.Gpu, null, TranscriptionEngine.Whisper, null, ct);
            Assert.True(after.TranscriptionReady);
            Assert.True(after.DiarizationReady);
            Assert.True(File.Exists(Path.Combine(models, "segmentation-3.0", "model.onnx")));

            var audio = Path.Combine(meeting, "combined_audio.wav");
            var t = await api.TranscribeAsync(new TranscribeRequest(audio, 0, "pt", Device.Gpu), ct);
            var d = await api.DiarizeAsync(new DiarizeRequest(audio, Device.Gpu), ct);

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"transcription {t.Seconds:F1}s on {t.DeviceUsed}, {t.Segments.Count} segments; diarization {d.Seconds:F1}s on {d.DeviceUsed}, {d.Centroids.Count} speakers");
            Assert.True(t.Segments.Count > 100);
            Assert.Equal(5, d.Centroids.Count);
            Assert.All(d.Centroids.Values, c => Assert.Equal(256, c.Length));
            lock (events)
            {
                Assert.Contains(events, e => e.Stage == WorkerStage.Download);
                Assert.Contains(events, e => e.Stage == WorkerStage.Transcribe && e.Done == e.Total);
                Assert.Contains(events, e => e.Stage == WorkerStage.Diarize && e.Done == e.Total);
            }
        }
        finally
        {
            // OpenVINO writes its compiled-model cache read-only
            foreach (var f in Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(home, recursive: true);
        }
    }
}
