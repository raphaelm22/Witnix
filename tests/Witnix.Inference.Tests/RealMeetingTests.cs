using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Witnix.Inference.Diarization;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Tests;

/// The library end to end on a real meeting, against the proof of concept's results on the
/// same file. Local only (gated models, private audio):
///   WITNIX_REAL_MEETING  a recording folder with combined_audio.wav
///   WITNIX_POC           the PoC folder (models/ and its results in out-pub/, out-ov/)
public class RealMeetingTests
{
    static readonly string? Meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
    static readonly string? Poc = Environment.GetEnvironmentVariable("WITNIX_POC");

    [Fact]
    public void Diarization_matches_the_proof_of_concept()
    {
        if (Meeting is null || Poc is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC");
        var audio = TestWav.ReadPcm16Mono(Path.Combine(Meeting, "combined_audio.wav"));
        using var diarizer = new Diarizer(
            Path.Combine(Poc, "models", "sherpa-onnx-pyannote-segmentation-3-0", "model.onnx"),
            Path.Combine(Poc, "models", "wespeaker-chunk-embedder.onnx"),
            CommunityPlda(), Path.Combine(Path.GetTempPath(), "tt-ov-cache"), new PriorityGate());
        diarizer.Load("GPU");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = diarizer.Run(audio, ct: TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine($"diarization {sw.Elapsed.TotalSeconds:F1}s on {result.EmbeddingDevice}, {result.Centroids.Count} speakers");

        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(Poc, "out-pub", Path.GetFileName(Meeting) + ".net-cpu+ov-vbx.json")))!;
        var refTurns = reference["turns"]!.AsArray().Select(t => new Diarizer.Turn(t![0]!.GetValue<double>(), t[1]!.GetValue<double>(), t[2]!.GetValue<string>())).ToList();
        Assert.Equal(refTurns.Select(t => t.Speaker).Distinct().Count(), result.Centroids.Count);
        var agreement = FrameAgreement(refTurns, result.Turns, audio.Length / 16000.0);
        Assert.True(agreement >= 0.99, $"frame agreement with the PoC {agreement:P2} (device {result.EmbeddingDevice})");
    }

    [Fact]
    public void Transcription_matches_the_proof_of_concept()
    {
        if (Meeting is null || Poc is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC");
        var audio = TestWav.ReadPcm16Mono(Path.Combine(Meeting, "combined_audio.wav"));
        using var vad = new SileroVad(Path.Combine(Poc, "models", "silero_vad_v6.onnx"));
        using var t = new WhisperTranscriber(WhisperModelDir(), vad, Path.Combine(Path.GetTempPath(), "tt-ov-cache"), new PriorityGate());
        t.Load("GPU");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var segments = t.Transcribe(audio, 0, "pt", ct: TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper?.WriteLine($"transcription {sw.Elapsed.TotalSeconds:F1}s on {t.Device}, {segments.Count} segments");

        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(Poc, "out-ov", Path.GetFileName(Meeting) + ".net-ovgenai.json")))!;
        var refWords = Words(reference["segments"]!.AsArray().Select(s => s![2]!.GetValue<string>()));
        var wer = Wer(refWords, Words(segments.Select(s => s.Text)));
        Assert.True(wer <= 0.01, $"WER against the PoC {wer:P2} on {t.Device}");
    }

    static Plda CommunityPlda()
    {
        var snapshots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache", "huggingface", "hub", "models--pyannote--speaker-diarization-community-1", "snapshots");
        var dir = Path.Combine(Directory.GetDirectories(snapshots)[0], "plda");
        return new Plda(Path.Combine(dir, "xvec_transform.npz"), Path.Combine(dir, "plda.npz"));
    }

    static string WhisperModelDir() => Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".cache", "huggingface", "hub", "models--OpenVINO--whisper-large-v3-turbo-int8-ov", "snapshots"))[0];

    // share of 10 ms frames where both sides name the same set of speakers, after mapping labels
    static double FrameAgreement(List<Diarizer.Turn> a, List<Diarizer.Turn> b, double duration)
    {
        var n = (int)(duration * 100);
        HashSet<string>[] Frames(List<Diarizer.Turn> turns)
        {
            var f = Enumerable.Range(0, n).Select(_ => new HashSet<string>()).ToArray();
            foreach (var t in turns)
                for (var i = (int)(t.Start * 100); i < Math.Min(n, (int)(t.End * 100)); i++) f[i].Add(t.Speaker);
            return f;
        }
        var fa = Frames(a);
        var fb = Frames(b);
        // map each label of b to the label of a it co-occurs with most
        var map = b.Select(t => t.Speaker).Distinct().ToDictionary(s => s, s =>
            Enumerable.Range(0, n).Where(i => fb[i].Contains(s)).SelectMany(i => fa[i]).GroupBy(x => x)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? s);
        var same = Enumerable.Range(0, n).Count(i => fa[i].SetEquals(fb[i].Select(s => map[s])));
        return same / (double)n;
    }

    internal static string[] Words(IEnumerable<string> texts) =>
        Regex.Matches(string.Join(" ", texts).ToLowerInvariant(), @"\w+").Select(m => m.Value).ToArray();

    internal static double Wer(string[] r, string[] h)
    {
        var prev = Enumerable.Range(0, h.Length + 1).ToArray();
        for (var i = 1; i <= r.Length; i++)
        {
            var cur = new int[h.Length + 1];
            cur[0] = i;
            for (var j = 1; j <= h.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
            prev = cur;
        }
        return prev[h.Length] / (double)r.Length;
    }
}

static class TestWav
{
    public static float[] ReadPcm16Mono(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "data")
            {
                var count = Math.Min(size, bytes.Length - pos - 8) / 2;
                var samples = new float[count];
                for (var i = 0; i < count; i++) samples[i] = BitConverter.ToInt16(bytes, pos + 8 + i * 2) / 32768f;
                return samples;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException(path);
    }
}
