using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Witnix.Inference.Apple;
using Witnix.Inference.Nvidia;
using Witnix.Inference.OpenVino;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Diarization;

/// pyannote community-1 speaker diarization, reimplemented:
/// 1. segmentation-3.0 on 10 s windows every 1 s (ONNX Runtime, CPU, several sessions side by side);
/// 2. one WeSpeaker pass per window, each local speaker pooled with its own frame weights
///    (OpenVINO on the Intel GPU, or DirectML on an NVIDIA GPU, when it works), pipelined with 1 so both devices stay busy;
/// 3. AHC + VBx with PLDA on the well-separated embeddings;
/// 4. constrained assignment of every window's speakers, then frame-level reconstruction.
/// On three real meetings this matched pyannote at 99.1–99.7% of frames, 1.7–2x faster.
public sealed class Diarizer : IDisposable
{
    public const int SampleRate = 16000;
    const int Win = 160000, Step = 16000, SegFrames = 589, FrameShift = 270, RecField = 991;
    const int Batch = 32;               // embedding batch, fixed for the GPU
    // segmentation: several small sessions side by side instead of one with many threads, as
    // its LSTM is sequential in time and uses extra threads poorly. On 20 cores, 5 x 4 threads
    // with batches of 8 segment 1.55x faster than 1 x 10 threads with batches of 32, same
    // output and about the same memory (the SincNet activations grow with the batch); with the
    // embedder on the NVIDIA GPU a 112 min meeting diarized in 41 s instead of 88 s
    const int SegBatch = 8, SegThreads = 4;
    const double MinActiveRatio = 0.2;  // pyannote: embeddings trained on need 20% clean frames
    static readonly int FbankFrames = Fbank.NumFrames(Win);
    static readonly int[][] Powerset = [[], [0], [1], [2], [0, 1], [0, 2], [1, 2]];

    readonly InferenceSession[] segmentation;
    readonly string embedderPath;
    readonly string? cacheDir;
    readonly Plda plda;
    IStaticModel? embedder;

    readonly PriorityGate gate;

    public Diarizer(string segmentationModel, string embedderModel, Plda plda, string? cacheDir, PriorityGate gate)
    {
        this.gate = gate;
        var o = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Min(SegThreads, Environment.ProcessorCount),
        };
        segmentation = new InferenceSession[Math.Max(1, Environment.ProcessorCount / SegThreads)];
        for (var i = 0; i < segmentation.Length; i++) segmentation[i] = new InferenceSession(segmentationModel, o);
        embedderPath = embedderModel;
        this.plda = plda;
        this.cacheDir = cacheDir;
    }

    /// The device the embedder runs on now: "NVIDIA", "GPU" or "CPU".
    public string? EmbeddingDevice => embedder?.Device;

    public sealed record Turn(double Start, double End, string Speaker);

    public sealed record Result(List<Turn> Turns, Dictionary<string, float[]> Centroids, string EmbeddingDevice);

    public readonly record struct Progress(int WindowsDone, int Windows);

    /// Loads the embedder on the preferred device ("NVIDIA", "GPU" or "CPU"), falling back to the CPU.
    /// Returns the error that caused a fallback, if any.
    public Exception? Load(string preferredDevice)
    {
        using var _ = gate.Enter(priority: false);
        if (embedder?.Device == preferredDevice) return null;
        embedder?.Dispose();
        embedder = null;
        try
        {
            embedder = Compile(preferredDevice);
            return null;
        }
        catch (Exception e) when (preferredDevice != "CPU" && e is OpenVinoException or GpuBackendException)
        {
            embedder = Compile("CPU");
            return e;
        }
    }

    /// OpenVINO cannot run on an NVIDIA GPU: there the same ONNX runs on DirectML. A Mac has
    /// neither: ONNX Runtime with CoreML, or on the CPU.
    IStaticModel Compile(string device)
    {
        long[][] shapes = [[Batch, FbankFrames, 80], [Batch, 3, SegFrames]];
        if (OperatingSystem.IsMacOS()) return new OrtModel(embedderPath, device, cacheDir, shapes);
        if (device != "NVIDIA") return new OvModel(embedderPath, device, cacheDir, shapes);
        var adapter = DxgiAdapters.Nvidia() ?? throw new GpuBackendException("no NVIDIA adapter in DXGI");
        return new DmlModel(embedderPath, adapter, shapes);
    }

    public Result Run(float[] audio, Action<Progress>? progress = null, Action<Exception>? deviceFallback = null, CancellationToken ct = default,
        int? maxSpeakers = null)
    {
        if (embedder is null) Load("GPU");

        var starts = new List<int>();
        for (var s = 0; s + Win <= audio.Length; s += Step) starts.Add(s);
        if (audio.Length > Win && starts[^1] + Win < audio.Length) starts.Add(audio.Length - Win);
        if (audio.Length <= Win) starts.Add(0);
        var windows = starts.Count;
        var active = new bool[windows][,];

        // 1) segmentation on the CPU, ahead of the embeddings: each session takes the next batch
        //    of SegBatch windows; segDone[j] is set when batch j is in `active`
        var segBatches = (windows + SegBatch - 1) / SegBatch;
        var segDone = new ManualResetEventSlim[segBatches];
        for (var j = 0; j < segBatches; j++) segDone[j] = new ManualResetEventSlim();
        var nextSeg = -1;
        using var stopSegmentation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // all sessions only when the embedder is on the NVIDIA GPU, where segmentation is the
        // bottleneck; the Intel GPU shares power and memory with the CPU, and the CPU embedder
        // needs the cores, so there half (as many threads as one session had before) is faster
        var segSessions = embedder!.Device == "NVIDIA" ? segmentation : segmentation[..Math.Max(1, segmentation.Length / 2)];
        var segTask = Task.WhenAll(segSessions.Select(session => Task.Run(() =>
        {
            try
            {
                int j;
                while ((j = Interlocked.Increment(ref nextSeg)) < segBatches)
                {
                    stopSegmentation.Token.ThrowIfCancellationRequested();
                    Segment(session, j * SegBatch);
                    segDone[j].Set();
                }
            }
            catch
            {
                stopSegmentation.Cancel();   // the embeddings wait on segDone: wake them
                throw;
            }
        }, stopSegmentation.Token)));

        void Segment(InferenceSession session, int b0)
        {
            var n = Math.Min(SegBatch, windows - b0);
            var x = new DenseTensor<float>([n, 1, Win]);
            for (var i = 0; i < n; i++)
            {
                var s = starts[b0 + i];
                audio.AsSpan(s, Math.Min(Win, audio.Length - s)).CopyTo(x.Buffer.Span.Slice(i * Win));
            }
            using var r = session.Run([NamedOnnxValue.CreateFromTensor("x", x)]);
            var y = r.First().AsTensor<float>();
            for (var i = 0; i < n; i++)
            {
                var a = new bool[SegFrames, 3];
                for (var f = 0; f < SegFrames; f++)
                {
                    int best = 0;
                    var bestV = float.MinValue;
                    for (var c = 0; c < 7; c++)
                        if (y[i, f, c] > bestV)
                        {
                            bestV = y[i, f, c];
                            best = c;
                        }
                    foreach (var spk in Powerset[best]) a[f, spk] = true;
                }
                active[b0 + i] = a;
            }
        }

        // 2) embeddings: each local speaker pools its overlap-free frames, or all its frames when
        //    it has 2 or fewer of them (pyannote's get_embeddings + the app's #133)
        var chunkEmb = new float[windows][][];
        var clean = new int[windows, 3];
        // two sets of inputs: the CPU prepares the next batch (fbank, weights) while the GPU runs
        // this one, so neither waits for the other
        float[][] featBuffers = [new float[Batch * FbankFrames * 80], new float[Batch * FbankFrames * 80]];
        float[][] weightBuffers = [new float[Batch * 3 * SegFrames], new float[Batch * 3 * SegFrames]];
        var output = new float[Batch * 3 * 256];

        // windows 1 s apart overlap by 9 s: their fbank rows are computed once per batch here,
        // then each window normalizes its own copy (the same numbers as computing it alone)
        const int RowsPerStep = Step / Fbank.Shift;
        var melRows = new float[((Batch - 1) * RowsPerStep + FbankFrames) * 80];

        void Prepare(int b0, float[] feats, float[] weights)
        {
            var n = Math.Min(Batch, windows - b0);
            for (var j = b0 / SegBatch; j <= (b0 + n - 1) / SegBatch; j++) segDone[j].Wait(stopSegmentation.Token);
            Array.Clear(feats);
            Array.Clear(weights);
            var s0 = starts[b0];
            var shared = 0;
            if (s0 % Fbank.Shift == 0)
                while (shared < n && starts[b0 + shared] == s0 + shared * Step && s0 + shared * Step + Win <= audio.Length) shared++;
            if (shared > 0)
            {
                var rows = (shared - 1) * RowsPerStep + FbankFrames;
                const int Chunk = 256;
                Parallel.For(0, (rows + Chunk - 1) / Chunk, k =>
                {
                    var count = Math.Min(Chunk, rows - k * Chunk);
                    Fbank.LogMel(audio.AsSpan(s0), k * Chunk, count, melRows.AsSpan(k * Chunk * 80, count * 80));
                });
            }
            Parallel.For(0, n, i =>
            {
                var dest = feats.AsSpan(i * FbankFrames * 80, FbankFrames * 80);
                if (i < shared)
                {
                    melRows.AsSpan(i * RowsPerStep * 80, FbankFrames * 80).CopyTo(dest);
                    Fbank.Normalize(dest);
                    return;
                }
                var s = starts[b0 + i];
                var chunk = new float[Win];
                audio.AsSpan(s, Math.Min(Win, audio.Length - s)).CopyTo(chunk);
                Fbank.Compute(chunk, dest);
            });
            for (var i = 0; i < n; i++)
            {
                var w = b0 + i;
                for (var spk = 0; spk < 3; spk++)
                {
                    var c = 0;
                    for (var f = 0; f < SegFrames; f++)
                        if (active[w][f, spk] && !active[w][f, (spk + 1) % 3] && !active[w][f, (spk + 2) % 3]) c++;
                    clean[w, spk] = c;
                    for (var f = 0; f < SegFrames; f++)
                    {
                        var on = active[w][f, spk] && (c <= 2 || (!active[w][f, (spk + 1) % 3] && !active[w][f, (spk + 2) % 3]));
                        weights[(i * 3 + spk) * SegFrames + f] = on ? 1 : 0;
                    }
                }
            }
        }

        Task? next = null;
        try
        {
            Prepare(0, featBuffers[0], weightBuffers[0]);
            for (var b0 = 0; b0 < windows; b0 += Batch)
            {
                var n = Math.Min(Batch, windows - b0);
                var buf = b0 / Batch % 2;
                var (feats, weights) = (featBuffers[buf], weightBuffers[buf]);
                var nb = b0 + Batch;
                next = nb < windows ? Task.Run(() => Prepare(nb, featBuffers[1 - buf], weightBuffers[1 - buf]), ct) : null;
                // one embedding batch at a time on the GPU; a live batch may go in between
                using (gate.Enter(priority: false, ct))
                {
                    try
                    {
                        embedder!.Infer([feats, weights], output);
                    }
                    catch (Exception e) when (embedder!.Device != "CPU" && e is OpenVinoException or GpuBackendException)
                    {
                        deviceFallback?.Invoke(e);
                        embedder.Dispose();
                        embedder = Compile("CPU");
                        embedder.Infer([feats, weights], output);
                    }
                }
                for (var i = 0; i < n; i++)
                {
                    chunkEmb[b0 + i] = new float[3][];
                    for (var spk = 0; spk < 3; spk++)
                        chunkEmb[b0 + i][spk] = output.AsSpan((i * 3 + spk) * 256, 256).ToArray();
                }
                progress?.Invoke(new Progress(b0 + n, windows));
                next?.GetAwaiter().GetResult();
            }
            segTask.GetAwaiter().GetResult();
        }
        catch
        {
            stopSegmentation.Cancel();
            // neither the next batch's preparation nor a segmentation session may outlive this call
            try { next?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            try { segTask.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            // a failed segmentation cancels the embeddings: report its error, not the cancellation
            if (segTask.Exception?.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) is { } segError)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(segError);
            throw;
        }

        // 3) clustering on the embeddings with enough clean frames
        var train = new List<(int W, int Spk)>();
        for (var w = 0; w < windows; w++)
            for (var spk = 0; spk < 3; spk++)
                if (clean[w, spk] >= MinActiveRatio * SegFrames) train.Add((w, spk));
        var rawCentroids = Vbx.Cluster(train.Select(t => chunkEmb[t.W][t.Spk]).ToArray(), plda);
        if (maxSpeakers is > 0 && rawCentroids.Length > maxSpeakers) rawCentroids = MergeClosest(rawCentroids, maxSpeakers.Value);
        var k = rawCentroids.Length;
        var unitCentroids = rawCentroids.Select(c => Normalize((float[])c.Clone())).ToArray();

        // constrained assignment per window (pyannote: linear_sum_assignment on 3 x k)
        var map = new Dictionary<(int, int), int>();
        for (var w = 0; w < windows && k > 0; w++)
        {
            var sc = new float[3, k];
            var act = new bool[3];
            for (var spk = 0; spk < 3; spk++)
            {
                for (var f = 0; f < SegFrames && !act[spk]; f++) act[spk] = active[w][f, spk];
                var v = Normalize((float[])chunkEmb[w][spk].Clone());
                for (var c = 0; c < k; c++) sc[spk, c] = act[spk] ? 1 + Dot(v, unitCentroids[c]) : -10;
            }
            var bestSum = float.MinValue;
            int[] best = [-1, -1, -1];
            for (var a = -1; a < k; a++)
                for (var b = -1; b < k; b++)
                    for (var c = -1; c < k; c++)
                    {
                        if ((a >= 0 && (a == b || a == c)) || (b >= 0 && b == c)) continue;
                        int[] pick = [a, b, c];
                        if (pick.Count(x => x >= 0) != Math.Min(3, k)) continue;
                        float s = 0;
                        for (var spk = 0; spk < 3; spk++)
                            if (pick[spk] >= 0) s += sc[spk, pick[spk]];
                        if (s > bestSum)
                        {
                            bestSum = s;
                            best = pick;
                        }
                    }
            for (var spk = 0; spk < 3; spk++)
                if (act[spk] && best[spk] >= 0) map[(w, spk)] = best[spk];
        }

        // 4) reconstruction on the global grid of segmentation frames: per frame, the top
        //    round(count / cover) clusters by score
        var gFrames = (int)Math.Ceiling((double)audio.Length / FrameShift) + SegFrames;
        var score = new float[gFrames, Math.Max(1, k)];
        var count = new float[gFrames];
        var cover = new int[gFrames];
        for (var w = 0; w < windows; w++)
        {
            var g0 = (int)Math.Round((double)starts[w] / FrameShift);
            for (var f = 0; f < SegFrames; f++)
            {
                var g = g0 + f;
                cover[g]++;
                for (var spk = 0; spk < 3; spk++)
                {
                    if (!active[w][f, spk]) continue;
                    count[g]++;
                    if (map.TryGetValue((w, spk), out var c)) score[g, c]++;
                }
            }
        }
        var turns = new List<Turn>();
        var open = new double[Math.Max(1, k)];
        Array.Fill(open, -1);
        static double T(int g) => (g * FrameShift + RecField / 2.0) / SampleRate;
        for (var g = 0; g <= gFrames; g++)
        {
            var on = new bool[Math.Max(1, k)];
            if (g < gFrames && cover[g] > 0)
            {
                var want = (int)Math.Round(count[g] / cover[g]);
                foreach (var c in Enumerable.Range(0, k).Where(c => score[g, c] > 0).OrderByDescending(c => score[g, c]).Take(want))
                    on[c] = true;
            }
            for (var c = 0; c < k; c++)
            {
                if (on[c] && open[c] < 0) open[c] = T(g);
                else if (!on[c] && open[c] >= 0)
                {
                    turns.Add(new Turn(open[c], T(g), Label(c)));
                    open[c] = -1;
                }
            }
        }
        turns.Sort((a, b) => a.Start.CompareTo(b.Start));
        var centroids = Enumerable.Range(0, k).ToDictionary(Label, c => rawCentroids[c]);
        return new Result(turns, centroids, embedder!.Device);
    }

    static string Label(int c) => $"SPEAKER_{c:00}";

    /// The user's maximum number of speakers: the two most similar centroids (cosine) merge,
    /// until the count fits.
    internal static float[][] MergeClosest(float[][] centroids, int max)
    {
        var groups = centroids.Select(c => (Sum: (float[])c.Clone(), Count: 1)).ToList();
        while (groups.Count > max)
        {
            var units = groups.Select(g => Normalize(g.Sum.Select(x => x / g.Count).ToArray())).ToList();
            (int A, int B) best = (0, 1);
            var bestCos = float.MinValue;
            for (var a = 0; a < groups.Count; a++)
                for (var b = a + 1; b < groups.Count; b++)
                {
                    var cos = Dot(units[a], units[b]);
                    if (cos > bestCos) (bestCos, best) = (cos, (a, b));
                }
            var merged = groups[best.A].Sum.Zip(groups[best.B].Sum, (x, y) => x + y).ToArray();
            groups[best.A] = (merged, groups[best.A].Count + groups[best.B].Count);
            groups.RemoveAt(best.B);
        }
        return groups.Select(g => g.Sum.Select(x => x / g.Count).ToArray()).ToArray();
    }

    static float Dot(float[] x, float[] y)
    {
        float s = 0;
        for (var i = 0; i < x.Length; i++) s += x[i] * y[i];
        return s;
    }

    static float[] Normalize(float[] v)
    {
        var n = MathF.Sqrt(v.Sum(x => x * x));
        if (n > 0)
            for (var i = 0; i < v.Length; i++) v[i] /= n;
        return v;
    }

    public void Dispose()
    {
        foreach (var s in segmentation) s.Dispose();
        embedder?.Dispose();
    }
}
