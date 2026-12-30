namespace Witnix.Core.Settings;

/// One Whisper size, in both forms the app runs: OpenVINO int8 (Intel GPU and CPU) and ggml
/// f16 (whisper.cpp on an NVIDIA GPU). Revisions and hashes are pinned: a model update
/// upstream never changes what a build runs.
public sealed record WhisperModel(
    string Id,
    bool EnglishOnly,
    string OpenVinoRepo,
    string OpenVinoRevision,
    long OpenVinoBytes,
    string GgmlFile,
    string GgmlSha256,
    long GgmlBytes);

public static class WhisperModels
{
    /// large-v3-turbo: the model the app was measured with, and the default.
    public const string DefaultId = "large-v3-turbo";

    static WhisperModel M(string id, string ovRevision, long ovBytes, string ggmlSha256, long ggmlBytes) =>
        new(id, id.EndsWith(".en", StringComparison.Ordinal), $"OpenVINO/whisper-{id}-int8-ov", ovRevision, ovBytes,
            $"ggml-{id}.bin", ggmlSha256, ggmlBytes);

    /// Smallest first. The .en models only transcribe English, a little better than the
    /// multilingual ones of the same size.
    public static readonly IReadOnlyList<WhisperModel> All =
    [
        M("tiny", "a850762d97243dee30f46ca309720541af619ab0", 48_803_202, "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21", 77_691_713),
        M("tiny.en", "5b32d1ceafd990018579cb0501ee0623865feb8f", 48_687_007, "921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f", 77_704_715),
        M("base", "0606293f0511136ada21755a265492f623a934b8", 84_718_419, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", 147_951_465),
        M("base.en", "3b292a83752fbfcad0bd6384bcf71d0b1fc4fe74", 84_601_946, "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002", 147_964_211),
        M("small", "5b831719e093f86e1970be663e524fe001489f9b", 256_761_816, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b", 487_601_967),
        M("small.en", "cc80452e452a46978219a7069ed96a6e47cabe44", 256_648_828, "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d", 487_614_201),
        M("medium", "8d43cce846729381f56bd45a1c70925cee2222ff", 784_031_699, "6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208", 1_533_763_059),
        M("medium.en", "6d1cdfd1b6065e651ed9fa6f9bbaf09a8538ea11", 783_915_157, "cc37e93478338ec7700281a7ac30a10128929eb8f427dda2e865faa8f6da4356", 1_533_774_781),
        M("large-v3", "5603442ef51120fc1d5bb6c8749d01592b14acb5", 1_568_411_870, "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2", 3_095_033_483),
        M("large-v3-turbo", "b568445dd5dc8c695bde596f8acbb4694fd6ba64", 828_096_445, "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69", 1_624_555_275),
    ];

    /// What "the best quality" transcribes with: the sizes that miss too much give way to the
    /// default, the larger ones stay as chosen.
    public static string ForBestQuality(string? id) =>
        IsSmall(id) ? DefaultId : Get(id).Id;

    public static bool IsSmall(string? id) => Get(id).Id.Split('.')[0] is "tiny" or "base" or "small";

    /// The model with this id; the default for null or an id this build does not know.
    public static WhisperModel Get(string? id) =>
        All.FirstOrDefault(m => m.Id == id) ?? All.First(m => m.Id == DefaultId);
}
