using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Inference.Nvidia;
using Witnix.Inference.Tiny;

namespace Witnix.Worker.Models;

/// Where each model comes from and where it lives on disk. Models already in the Hugging Face
/// cache (the Python app downloads Whisper and community-1 there) are used in place; anything
/// missing is downloaded into ~/.witnix/models, resumably, and checked against its
/// hash before it is used. On an NVIDIA GPU, Whisper runs on whisper.cpp's CUDA build, which is
/// not shipped with the app: it is downloaded with NVIDIA's cuBLAS into ~/.witnix/runtimes.
sealed class ModelStore(string modelsDir, string runtimesDir, string huggingFaceCache, HttpClient http)
{
    // pinned revisions: a model update upstream never changes what this build runs
    const string SegmentationRepo = "csukuangfj/sherpa-onnx-pyannote-segmentation-3-0";
    const string SegmentationRevision = "9403a6902bb58e3d5ae8c7e77c3422de279db2e0";
    const string SegmentationSha256 = "220ad67ca923bef2fa91f2390c786097bf305bceb5e261d4af67b38e938e1079";
    const string CommunityRepo = "pyannote/speaker-diarization-community-1";
    const string PldaRevision = "3533c8cf8e369892e6b79ff1bf80f7b0286a54ee";
    const string PldaTransformFile = "plda/xvec_transform.npz";
    const string PldaTransformSha256 = "325f1ce8e48f7e55e9c8aa47e05d2766b7c48c4b25b8de8dd751e7a4cc5fbe8f";
    const string PldaModelFile = "plda/plda.npz";
    const string PldaModelSha256 = "9b77bcd840692710dd3496f62ecfeed8d8e5f002fd991b785079b244eab7d255";
    // built from the public WeSpeaker model by tools/build_public_embedder.py, published with the releases
    const string EmbedderUrl = "https://github.com/raphaelm22/Witnix/releases/download/models-1/wespeaker-chunk-embedder.onnx";
    const string EmbedderSha256 = "8fbe530bc5ebbaef391a93b90d2f152a8a64293e50f2347052e2ff26444ca9f3";
    const string MiniLmRepo = "sentence-transformers/all-MiniLM-L6-v2";
    const string MiniLmRevision = "1110a243fdf4706b3f48f1d95db1a4f5529b4d41";
    const string MiniLmModelSha256 = "6fd5d72fe4589f189f8ebc006442dbb529bb7ce38f8082112682524616046452";
    const string MiniLmVocabSha256 = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";
    // the Whisper models (WhisperModels) converted for whisper.cpp, all from this revision
    const string GgmlRepo = "ggerganov/whisper.cpp";
    const string GgmlRevision = "5359861c739e955e79d9a303bcbc70fb988958b1";
    // whisper.cpp's CUDA 13 build; its version must match the Whisper.net package (Directory.Packages.props)
    const string CudaRuntimeVersion = "1.9.1";
    const string CudaRuntimeUrl = "https://api.nuget.org/v3-flatcontainer/whisper.net.runtime.cuda.windows/1.9.1/whisper.net.runtime.cuda.windows.1.9.1.nupkg";
    const string CudaRuntimeSha256 = "3b765c9690c114825af1e9fd48e8f2e6f8b798c314d29e27e09640da479dfceb";
    const long CudaRuntimeBytes = 142_586_522;
    // cuBLAS, which the CUDA build loads, from NVIDIA's redistributable archive (redistrib_13.5.0.json)
    const string CuBlasVersion = "13.10.0.20";
    const string CuBlasUrl = "https://developer.download.nvidia.com/compute/cuda/redist/libcublas/windows-x86_64/libcublas-windows-x86_64-13.10.0.20-archive.zip";
    const string CuBlasSha256 = "468d90ff5680fd08fd9130e6e443c6e0c934f2f98b6ae4189960b9d9039e8969";
    const long CuBlasBytes = 426_404_439;

    // the light engine's packs: the .gz files of this revision, checked as they are and kept unpacked
    const string TinyRepo = "TelegramMessenger/TinyASR";
    const string TinyRevision = "0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239";

    sealed record LightFile(string Name, string File, string Sha256, long Bytes);

    static readonly LightFile LatinPack = new("light", TinyAsr.LatinPack, "7f2dcfcf16abd076769291aff538afa48ae08697c1ec69b90c7b9896f28b2e20", LightEngine.LatinPackBytes);
    static readonly LightFile FrenchGermanPack = new("light_fr_de", TinyAsr.FrenchGermanPack, "bad824503ae2250abab9004e36e863746e540209e01200a2294314e185a6b226", LightEngine.FrenchGermanPackBytes);
    static readonly LightFile Lid = new("lid", TinyLid.Model, "40237963d6012b31ac8a62a3efe887f0a1a1a07ed6dd99bf0b3e48b739029876", LightEngine.DetectorBytes);

    /// One language needs its pack; detecting it needs both and the detector.
    static LightFile[] LightFiles(string? language) => language is null ? [LatinPack, FrenchGermanPack, Lid]
        : TinyAsr.PackFor(language) == TinyAsr.FrenchGermanPack ? [FrenchGermanPack] : [LatinPack];

    public string TinyDir => Path.Combine(modelsDir, "tinyasr");
    public string LidPath => Path.Combine(TinyDir, TinyLid.Model);
    /// The VAD TinyASR reads; it ships with the app, as VadPath does.
    public string TinyVadPath { get; } = Path.Combine(AppContext.BaseDirectory, "models", "silero_vad_tinyasr.onnx");
    /// Where the light engine's library is looked for.
    internal string LightLibrary { get; set; } = TinyAsr.DefaultDirectory;

    public string VadPath { get; } = Path.Combine(AppContext.BaseDirectory, "models", "silero_vad_v6.onnx");
    public string SegmentationPath => Path.Combine(modelsDir, "segmentation-3.0", "model.onnx");
    public string EmbedderPath => Path.Combine(modelsDir, "wespeaker-chunk-embedder.onnx");
    public string MiniLmModelPath => Path.Combine(modelsDir, "all-MiniLM-L6-v2", "model.onnx");
    public string MiniLmVocabPath => Path.Combine(modelsDir, "all-MiniLM-L6-v2", "vocab.txt");
    string OwnWhisperDir(WhisperModel m) => Path.Combine(modelsDir, $"whisper-{m.Id}-int8-ov");
    string OwnPldaDir => Path.Combine(modelsDir, "community-1");
    public string GgmlPath(WhisperModel m) => Path.Combine(modelsDir, "whisper-ggml", m.GgmlFile);

    /// whisper.cpp's CUDA runtime and cuBLAS, in runtimes\cuda\win-x64 under this folder.
    public string NvidiaRuntimeRoot => Path.Combine(runtimesDir, $"nvidia-whisper-{CudaRuntimeVersion}-cublas-{CuBlasVersion}");

    public bool NvidiaRuntimeReady => File.Exists(Path.Combine(NvidiaRuntimeRoot, ".complete"))
        && CppWhisper.RuntimeFiles.All(f => File.Exists(Path.Combine(NvidiaRuntimeRoot, f)));

    /// A complete Whisper folder: the HF cache snapshot when the Python app downloaded it. Files
    /// only appear once downloaded and verified, so their presence means complete.
    public string? WhisperDir(WhisperModel m) =>
        new[] { Snapshot(m.OpenVinoRepo, m.OpenVinoRevision), OwnWhisperDir(m) }.FirstOrDefault(IsWhisperDir);

    /// Where the Worker's lines go; tests read them.
    internal Action<string> Log { get; set; } = Console.Error.WriteLine;
    bool unpinnedLogged;

    /// The speaker clustering's two files. First choice is a folder holding both as pinned: the
    /// HF cache the Python app downloaded them to (any snapshot), or ours. Failing that, a
    /// snapshot of that cache is taken as it is, when both can be read: who has no token keeps
    /// the speakers. Ours has to match, or is downloaded again.
    public (string Transform, string Plda)? PldaPaths
    {
        get
        {
            var snapshots = Snapshots(CommunityRepo);
            foreach (var root in snapshots.Append(OwnPldaDir))
            {
                var (t, p) = PldaFiles(root);
                if (Matches(t, PldaTransformSha256) && Matches(p, PldaModelSha256)) return (t, p);
            }
            foreach (var root in snapshots)
            {
                var (t, p) = PldaFiles(root);
                if (!Readable(t) || !Readable(p)) continue;
                if (!unpinnedLogged) Log($"PLDA: using the Hugging Face cache copy in {root}, which is not the pinned one");
                unpinnedLogged = true;
                return (t, p);
            }
            return null;
        }
    }

    static (string Transform, string Plda) PldaFiles(string root) =>
        (Path.Combine(root, PldaTransformFile), Path.Combine(root, PldaModelFile));

    static bool Readable(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return file.Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// False for a file that is missing or cannot be read (held, a link to nothing): it is not
    /// usable, and the next copy is looked at.
    static bool Matches(string path, string sha256)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(file)) == sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// What transcribing on `device` with `engine` in `language` needs, then the rest. For
    /// Whisper (`whisperModel`: a WhisperModels id), "whisper" is the model of the device's
    /// engine and "nvidia" (the CUDA runtime) is listed only for an NVIDIA GPU; for the light
    /// engine, the packs of the language.
    public ModelsStatus Status(Device device, string? whisperModel, TranscriptionEngine engine, string? language)
    {
        var (resolved, unavailable) = InferenceEngine.ResolveEngine(engine, device, language, LightLibrary);
        var m = WhisperModels.Get(whisperModel);
        return new([
        .. resolved == TranscriptionEngine.Light
            ? LightFiles(language).Select(f => new ModelState(f.Name, File.Exists(Path.Combine(TinyDir, f.File)), f.Bytes, false))
            : OperatingSystem.IsMacOS() ? [new("whisper", File.Exists(GgmlPath(m)), m.GgmlBytes, false)]
            : InferenceEngine.ResolveDevice(device) == "NVIDIA"
            ? new ModelState[] { new("whisper", File.Exists(GgmlPath(m)), m.GgmlBytes, false), new("nvidia", NvidiaRuntimeReady, CudaRuntimeBytes + CuBlasBytes, false) }
            : [new("whisper", WhisperDir(m) is not null, m.OpenVinoBytes, false)],
        new("vad", File.Exists(VadPath), 1_245_151, false),
        new("segmentation", File.Exists(SegmentationPath), 5_992_913, false),
        new("embedder", File.Exists(EmbedderPath), 26_539_657, false),
        new("plda", PldaPaths is not null, 0, true),
        new("search", File.Exists(MiniLmModelPath) && File.Exists(MiniLmVocabPath), 90_636_722, false),
        ], resolved, unavailable);
    }

    /// The semantic search model (all-MiniLM-L6-v2, Apache-2.0), downloaded on the first search.
    public async Task EnsureSearchAsync(Action<WorkerProgress> progress, CancellationToken ct)
    {
        if (!File.Exists(MiniLmModelPath))
            await DownloadAsync(HfUrl(MiniLmRepo, MiniLmRevision, "onnx/model.onnx"), MiniLmModelPath, MiniLmModelSha256, null, "search model", progress, ct);
        if (!File.Exists(MiniLmVocabPath))
            await DownloadAsync(HfUrl(MiniLmRepo, MiniLmRevision, "vocab.txt"), MiniLmVocabPath, MiniLmVocabSha256, null, "search vocabulary", progress, ct);
    }

    public async Task EnsureAsync(bool diarization, string? token, Device device, string? whisperModel, TranscriptionEngine engine, string? language,
        Action<WorkerProgress> progress, CancellationToken ct)
    {
        if (InferenceEngine.ResolveEngine(engine, device, language, LightLibrary).Engine == TranscriptionEngine.Light)
            foreach (var f in LightFiles(language))
            {
                var target = Path.Combine(TinyDir, f.File);
                if (!File.Exists(target))
                    await DownloadGzAsync(HfUrl(TinyRepo, TinyRevision, $"models/{f.File}.gz"), target, f.Sha256, $"TinyASR {f.File}", progress, ct);
            }
        else await EnsureWhisperAsync(InferenceEngine.ResolveDevice(device), WhisperModels.Get(whisperModel), progress, ct);
        if (!diarization) return;
        if (!File.Exists(SegmentationPath))
            await DownloadAsync(HfUrl(SegmentationRepo, SegmentationRevision, "model.onnx"), SegmentationPath, SegmentationSha256, null, "segmentation", progress, ct);
        if (!File.Exists(EmbedderPath))
            await DownloadAsync(EmbedderUrl, EmbedderPath, EmbedderSha256, null, "embedder", progress, ct);
        await EnsurePldaAsync(token, progress, ct);
    }

    /// Downloads a gzipped file, checks the hash of what was downloaded and keeps it unpacked.
    internal async Task DownloadGzAsync(string url, string target, string sha256, string label, Action<WorkerProgress> progress, CancellationToken ct)
    {
        var gz = target + ".gz";
        if (!Matches(gz, sha256)) await DownloadAsync(url, gz, sha256, null, label, progress, ct);
        // under another name until whole: a file in place is taken as complete
        var part = target + ".unpacked";
        await using (var packed = new GZipStream(File.OpenRead(gz), CompressionMode.Decompress))
        await using (var file = File.Create(part))
            await packed.CopyToAsync(file, ct);
        File.Move(part, target, overwrite: true);
        File.Delete(gz);
    }

    /// The only gated files: downloaded with the user's token.
    internal async Task EnsurePldaAsync(string? token, Action<WorkerProgress> progress, CancellationToken ct)
    {
        if (PldaPaths is not null) return;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Speaker diarization needs a Hugging Face token with the pyannote/speaker-diarization-community-1 terms accepted.");
        foreach (var (file, sha256) in new[] { (PldaTransformFile, PldaTransformSha256), (PldaModelFile, PldaModelSha256) })
        {
            var target = Path.Combine(OwnPldaDir, file);
            if (!Matches(target, sha256))
                await DownloadAsync(HfUrl(CommunityRepo, PldaRevision, file), target, sha256, token, CommunityRepo + "/" + file, progress, ct);
        }
    }

    /// The Whisper model for an engine device ("NVIDIA", "GPU" or "CPU"), and for NVIDIA the
    /// CUDA runtime too. A Mac uses the whisper.cpp model on either device.
    public async Task EnsureWhisperAsync(string device, WhisperModel m, Action<WorkerProgress> progress, CancellationToken ct)
    {
        if (device != "NVIDIA" && !OperatingSystem.IsMacOS())
        {
            if (WhisperDir(m) is null) await DownloadRepoAsync(m.OpenVinoRepo, m.OpenVinoRevision, OwnWhisperDir(m), progress, ct);
            return;
        }
        if (!File.Exists(GgmlPath(m)))
            await DownloadAsync(HfUrl(GgmlRepo, GgmlRevision, m.GgmlFile), GgmlPath(m), m.GgmlSha256, null, $"whisper {m.Id} (whisper.cpp)", progress, ct);
        if (device == "NVIDIA" && !NvidiaRuntimeReady) await DownloadNvidiaRuntimeAsync(progress, ct);
    }

    /// whisper.cpp's CUDA DLLs from the Whisper.net NuGet package and cuBLAS from NVIDIA's
    /// archive, each checked against its pinned SHA-256; only the DLLs are kept.
    async Task DownloadNvidiaRuntimeAsync(Action<WorkerProgress> progress, CancellationToken ct)
    {
        var root = NvidiaRuntimeRoot;
        var dir = Path.Combine(root, CppWhisper.RuntimeSubdirectory);
        var downloads = Path.Combine(runtimesDir, "downloads");
        var nupkg = Path.Combine(downloads, $"whisper.net.runtime.cuda.windows.{CudaRuntimeVersion}.nupkg");
        var cublas = Path.Combine(downloads, $"libcublas-{CuBlasVersion}.zip");
        if (!File.Exists(nupkg)) await DownloadAsync(CudaRuntimeUrl, nupkg, CudaRuntimeSha256, null, "whisper.cpp CUDA runtime", progress, ct);
        if (!File.Exists(cublas)) await DownloadAsync(CuBlasUrl, cublas, CuBlasSha256, null, "NVIDIA cuBLAS", progress, ct);
        Directory.CreateDirectory(dir);
        Extract(nupkg, e => e.FullName.StartsWith("build/win-x64/", StringComparison.Ordinal) && e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), dir);
        Extract(cublas, e => e.Name is "cublas64_13.dll" or "cublasLt64_13.dll" && e.FullName.Contains("/bin/", StringComparison.Ordinal), dir);
        if (!CppWhisper.RuntimeFiles.All(f => File.Exists(Path.Combine(root, f))))
            throw new InvalidDataException("The NVIDIA runtime archives did not hold the expected DLLs.");
        await File.WriteAllTextAsync(Path.Combine(root, ".complete"), $"{CudaRuntimeVersion} {CuBlasVersion}", ct);
        File.Delete(nupkg);
        File.Delete(cublas);
    }

    static void Extract(string archive, Func<ZipArchiveEntry, bool> keep, string dir)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var e in zip.Entries.Where(keep))
        {
            // entry names flattened to the file name: nothing can land outside `dir`
            var target = Path.Combine(dir, Path.GetFileName(e.FullName));
            e.ExtractToFile(target + ".part", overwrite: true);
            File.Move(target + ".part", target, overwrite: true);
        }
    }

    /// Downloads a public repo's files at a pinned revision, verifying LFS files by the SHA-256
    /// Hugging Face lists for that revision and the others by their size, then marks the folder
    /// complete.
    async Task DownloadRepoAsync(string repo, string revision, string dest, Action<WorkerProgress> progress, CancellationToken ct)
    {
        using var res = await http.GetAsync($"https://huggingface.co/api/models/{repo}/tree/{revision}?recursive=1", ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"{repo} at {revision}: the file list could not be downloaded (HTTP {(int)res.StatusCode}).", null, res.StatusCode);
        var entries = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!.AsArray()
            .Select(e => e!.AsObject())
            .Where(e => e["type"]?.GetValue<string>() == "file")
            .ToList();
        foreach (var e in entries)
        {
            var path = e["path"]!.GetValue<string>();
            var sha = e["lfs"]?["oid"]?.GetValue<string>();
            var size = e["size"]?.GetValue<long>();
            var target = Path.Combine(dest, path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target) && new FileInfo(target).Length == size) continue;
            await DownloadAsync(HfUrl(repo, revision, path), target, sha, null, repo + "/" + path, progress, ct, size);
        }
        await File.WriteAllTextAsync(Path.Combine(dest, ".complete"), revision, ct);
    }

    /// Resumable download into "<target>.part", renamed only once the hash (or, without one,
    /// the size) checks out.
    async Task DownloadAsync(string url, string target, string? sha256, string? token, string label,
        Action<WorkerProgress> progress, CancellationToken ct, long? size = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException($"Access refused downloading {label}.");
        if (res.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) have = 0; // already whole, verify below
        else
        {
            if (!res.IsSuccessStatusCode)
                throw new HttpRequestException($"{label}: the download failed (HTTP {(int)res.StatusCode}).", null, res.StatusCode);
            if (res.StatusCode != HttpStatusCode.PartialContent) have = 0; // server ignored the range: start over
            var total = have + (res.Content.Headers.ContentLength ?? 0);
            await using var src = await res.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buffer = new byte[1 << 20];
            int read;
            long done = have, reported = 0;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (done - reported >= 8 << 20 || done == total)
                {
                    progress(new WorkerProgress(WorkerStage.Download, done, total, label));
                    reported = done;
                }
            }
        }
        if (sha256 is not null)
        {
            // closed before the delete: Windows refuses to delete an open file
            string hash;
            await using (var fs = File.OpenRead(part)) hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
            if (hash != sha256)
            {
                File.Delete(part);
                throw new InvalidDataException($"{label}: SHA-256 mismatch, the download was discarded.");
            }
        }
        else if (size is { } expected && new FileInfo(part).Length != expected)
        {
            File.Delete(part);
            throw new InvalidDataException($"{label}: size mismatch, the download was discarded.");
        }
        File.Move(part, target, overwrite: true);
    }

    static string HfUrl(string repo, string revision, string path) => $"https://huggingface.co/{repo}/resolve/{revision}/{path}";

    string? Snapshot(string repo, string revision)
    {
        var dir = Path.Combine(huggingFaceCache, "models--" + repo.Replace("/", "--"), "snapshots", revision);
        return Directory.Exists(dir) ? dir : null;
    }

    string[] Snapshots(string repo)
    {
        var dir = Path.Combine(huggingFaceCache, "models--" + repo.Replace("/", "--"), "snapshots");
        return Directory.Exists(dir) ? Directory.GetDirectories(dir) : [];
    }

    static bool IsWhisperDir(string? d) => d is not null
        && new[] { "openvino_encoder_model.xml", "openvino_encoder_model.bin", "openvino_decoder_model.xml", "openvino_decoder_model.bin",
                   "openvino_tokenizer.xml", "openvino_detokenizer.xml", "generation_config.json" }.All(f => File.Exists(Path.Combine(d, f)));

    public static string DefaultHuggingFaceCache =>
        Environment.GetEnvironmentVariable("HF_HUB_CACHE")
        ?? (Environment.GetEnvironmentVariable("HF_HOME") is { } home ? Path.Combine(home, "hub") : null)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "huggingface", "hub");
}
