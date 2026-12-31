using System.Text.Json.Nodes;
using Witnix.Inference.Nvidia;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Tests;

public class NvidiaTests
{
    static readonly NvidiaGpu.Gpu Blackwell = new("NVIDIA GeForce RTX 5070 Laptop GPU", 12, 0);
    static readonly NvidiaGpu.Gpu Turing = new("NVIDIA GeForce RTX 2060", 7, 5);
    static readonly NvidiaGpu.Gpu Volta = new("NVIDIA TITAN V", 7, 0);
    static readonly NvidiaGpu.Gpu Pascal = new("NVIDIA GeForce GTX 1080", 6, 1);

    [Fact]
    public void Only_Turing_or_newer_on_a_CUDA_13_driver_is_usable()
    {
        var info = new NvidiaGpu.Info([Pascal, Blackwell, Volta, Turing], 13050);
        Assert.Equal([Blackwell, Turing], info.Usable);
    }

    [Fact]
    public void A_driver_older_than_CUDA_13_makes_no_GPU_usable()
    {
        Assert.Empty(new NvidiaGpu.Info([Blackwell], 12090).Usable);
        Assert.Empty(NvidiaGpu.Info.None.Usable);
    }

    [Fact]
    public void Detection_never_throws()
    {
        var info = NvidiaGpu.Detect();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"driver CUDA {info.DriverCuda}: " + string.Join(", ", info.Gpus.Select(g => $"{g.Name} ({g.ComputeMajor}.{g.ComputeMinor})")));
        Assert.All(info.Usable, g => Assert.Contains(g, info.Gpus));
    }

    [Fact]
    public void DXGI_lists_the_adapters_without_throwing()
    {
        var adapters = DxgiAdapters.List();
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", adapters.Select(a => $"{a.Index}: {a.VendorId:x4} {a.Name}")));
        Assert.Equal(adapters.FirstOrDefault(a => a.VendorId == DxgiAdapters.NvidiaVendor)?.Index, DxgiAdapters.Nvidia());
    }

    /// The speaker embedder on DirectML against OpenVINO on the CPU, on real windows of a
    /// meeting: the embeddings must agree (cosine ≥ 0.999 each), as the GPU may compute in
    /// lower precision and voice profiles compare these vectors. Local only:
    ///   WITNIX_REAL_MEETING  a recording folder with combined_audio.wav
    ///   WITNIX_EMBEDDER      wespeaker-chunk-embedder.onnx
    [Fact]
    public void The_embedder_on_DirectML_matches_OpenVINO_on_the_CPU()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var model = Environment.GetEnvironmentVariable("WITNIX_EMBEDDER");
        if (meeting is null || model is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_EMBEDDER");
        var nvidia = DxgiAdapters.Nvidia();
        if (nvidia is null) Assert.Skip("no NVIDIA adapter here");
        var adapter = nvidia.Value;
        const int win = 160000, batch = 32, segFrames = 589;
        var frames = Diarization.Fbank.NumFrames(win);
        var audio = TestWav.ReadPcm16Mono(Path.Combine(meeting, "combined_audio.wav"));
        var feats = new float[batch * frames * 80];
        var weights = new float[batch * 3 * segFrames];
        for (var i = 0; i < batch; i++)
        {
            // windows spread over the first 30 min; each local speaker pools a different third
            Diarization.Fbank.Compute(audio.AsSpan(i * 50 * 16000, win).ToArray(), feats.AsSpan(i * frames * 80, frames * 80));
            for (var spk = 0; spk < 3; spk++)
                for (var f = spk * segFrames / 3; f < (spk + 1) * segFrames / 3; f++) weights[(i * 3 + spk) * segFrames + f] = 1;
        }
        long[][] shapes = [[batch, frames, 80], [batch, 3, segFrames]];
        var gpu = new float[batch * 3 * 256];
        var cpu = new float[batch * 3 * 256];
        using (var dml = new DmlModel(model, adapter, shapes)) dml.Infer([feats, weights], gpu);
        using (var ov = new OpenVino.OvModel(model, "CPU", null, shapes)) ov.Infer([feats, weights], cpu);

        var cosines = Enumerable.Range(0, batch * 3).Select(k => Cosine(gpu.AsSpan(k * 256, 256), cpu.AsSpan(k * 256, 256))).ToList();
        TestContext.Current.TestOutputHelper?.WriteLine($"cosine DirectML vs OpenVINO CPU: min {cosines.Min():F6}, mean {cosines.Average():F6}");
        Assert.All(cosines, c => Assert.True(c >= 0.999, $"cosine {c:F6}"));
    }

    static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double d = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            d += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return d / Math.Sqrt(na * nb);
    }

    [Fact]
    public void The_runtime_files_are_the_CUDA_build_and_cuBLAS()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths");
        Assert.Contains(@"runtimes\cuda\win-x64\ggml-cuda-whisper.dll", CppWhisper.RuntimeFiles);
        Assert.Contains(@"runtimes\cuda\win-x64\whisper.dll", CppWhisper.RuntimeFiles);
        Assert.Contains(@"runtimes\cuda\win-x64\cublas64_13.dll", CppWhisper.RuntimeFiles);
        Assert.Contains(@"runtimes\cuda\win-x64\cublasLt64_13.dll", CppWhisper.RuntimeFiles);
    }

    /// whisper.cpp on the NVIDIA GPU, through the same VAD and batches, on the first 15 min of a
    /// real meeting, against the transcript the app made of it (OpenVINO, Intel GPU). Local only:
    ///   WITNIX_REAL_MEETING    a recording folder with combined_audio.wav and transcript.json
    ///   WITNIX_NVIDIA_RUNTIME  the runtime folder (~/.witnix/runtimes/nvidia-whisper-...)
    ///   WITNIX_GGML            ggml-large-v3-turbo.bin
    ///   WITNIX_VAD             silero_vad_v6.onnx
    [Fact]
    public void Transcription_on_the_NVIDIA_GPU_matches_the_Intel_GPU()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var runtime = Environment.GetEnvironmentVariable("WITNIX_NVIDIA_RUNTIME");
        var model = Environment.GetEnvironmentVariable("WITNIX_GGML");
        var vadPath = Environment.GetEnvironmentVariable("WITNIX_VAD");
        if (meeting is null || runtime is null || model is null || vadPath is null)
            Assert.Skip("set WITNIX_REAL_MEETING, WITNIX_NVIDIA_RUNTIME, WITNIX_GGML and WITNIX_VAD");
        if (!NvidiaGpu.Available) Assert.Skip("no NVIDIA GPU usable here");
        const double seconds = 900;

        var audio = TestWav.ReadPcm16Mono(Path.Combine(meeting, "combined_audio.wav"));
        audio = audio[..Math.Min(audio.Length, (int)(seconds * 16000))];
        using var vad = new SileroVad(vadPath);
        using var t = new WhisperTranscriber(_ => new CppWhisper(model, runtime), vad, new PriorityGate());
        Assert.Null(t.Load("NVIDIA"));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var segments = t.Transcribe(audio, 0, "pt", ct: TestContext.Current.CancellationToken);
        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(meeting, "transcript.json")))!["segments"]!.AsArray()
            .Where(s => s!["start"]!.GetValue<double>() < seconds).Select(s => s!["text"]!.GetValue<string>());
        var wer = RealMeetingTests.Wer(RealMeetingTests.Words(reference), RealMeetingTests.Words(segments.Select(s => s.Text)));
        TestContext.Current.TestOutputHelper?.WriteLine($"transcription {sw.Elapsed.TotalSeconds:F1}s on {t.Device}, {segments.Count} segments, {wer:P1} of words differ");

        Assert.Equal("NVIDIA", t.Device);
        // measured 3.6% (fillers, contractions, names); the same OpenVINO on two machines: 0.9%
        Assert.True(wer <= 0.06, $"{wer:P1} of words differ from the Intel GPU's transcript");
    }

    /// whisper.cpp tells what it heard when nobody said the language: 2 min of a real meeting,
    /// against the language its transcript.json has. Local only, with the same variables.
    [Fact]
    public void The_NVIDIA_GPU_says_the_language_it_heard()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var runtime = Environment.GetEnvironmentVariable("WITNIX_NVIDIA_RUNTIME");
        var model = Environment.GetEnvironmentVariable("WITNIX_GGML");
        var vadPath = Environment.GetEnvironmentVariable("WITNIX_VAD");
        if (meeting is null || runtime is null || model is null || vadPath is null)
            Assert.Skip("set WITNIX_REAL_MEETING, WITNIX_NVIDIA_RUNTIME, WITNIX_GGML and WITNIX_VAD");
        if (!NvidiaGpu.Available) Assert.Skip("no NVIDIA GPU usable here");

        var audio = TestWav.ReadPcm16Mono(Path.Combine(meeting, "combined_audio.wav"));
        audio = audio[..Math.Min(audio.Length, 120 * 16000)];
        using var vad = new SileroVad(vadPath);
        using var t = new WhisperTranscriber(_ => new CppWhisper(model, runtime), vad, new PriorityGate());
        Assert.Null(t.Load("NVIDIA"));

        var segments = t.Transcribe(audio, 0, language: null, ct: TestContext.Current.CancellationToken);

        var known = JsonNode.Parse(File.ReadAllText(Path.Combine(meeting, "transcript.json")))!["language"]!.GetValue<string>();
        Assert.Equal(known, WhisperTranscriber.SpokenLanguage(segments));
    }
}
