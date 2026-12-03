using Witnix.Inference.Diarization;

namespace Witnix.Inference.Tests;

public class LinAlgTests
{
    [Fact]
    public void Generalized_eigen_solves_B_v_equals_lambda_W_v()
    {
        var rng = new Random(7);
        const int n = 12;
        var b = RandomSpd(rng, n);
        var w = RandomSpd(rng, n);
        var (values, v) = LinAlg.GeneralizedEigenSymmetric(b, w);

        for (var j = 1; j < n; j++) Assert.True(values[j] >= values[j - 1], "eigenvalues ascending");
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                double bv = 0, wv = 0;
                for (var k = 0; k < n; k++)
                {
                    bv += b[i, k] * v[k, j];
                    wv += w[i, k] * v[k, j];
                }
                Assert.Equal(bv, values[j] * wv, 8);
            }
        // Vᵀ W V = I
        for (var p = 0; p < n; p++)
            for (var q = 0; q < n; q++)
            {
                double s = 0;
                for (var i = 0; i < n; i++)
                    for (var k = 0; k < n; k++) s += v[i, p] * w[i, k] * v[k, q];
                Assert.Equal(p == q ? 1 : 0, s, 8);
            }
    }

    [Fact]
    public void Spd_inverse_is_an_inverse()
    {
        var a = RandomSpd(new Random(3), 9);
        var inv = LinAlg.InverseSpd(a);
        for (var i = 0; i < 9; i++)
            for (var j = 0; j < 9; j++)
            {
                double s = 0;
                for (var k = 0; k < 9; k++) s += a[i, k] * inv[k, j];
                Assert.Equal(i == j ? 1 : 0, s, 9);
            }
    }

    static double[,] RandomSpd(Random rng, int n)
    {
        var m = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++) m[i, j] = rng.NextDouble() - 0.5;
        var a = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double s = i == j ? n : 0;
                for (var k = 0; k < n; k++) s += m[i, k] * m[j, k];
                a[i, j] = s;
            }
        return a;
    }
}

/// Against pyannote's own vbx_setup output on the real community-1 files. Local only: needs the
/// gated model in the Hugging Face cache and the PoC's reference export (WITNIX_POC).
public class PldaReferenceTests
{
    [Fact]
    public void Matches_pyannote_vbx_setup()
    {
        var snapshots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache", "huggingface", "hub", "models--pyannote--speaker-diarization-community-1", "snapshots");
        var poc = Environment.GetEnvironmentVariable("WITNIX_POC");
        if (!Directory.Exists(snapshots) || poc is null) Assert.Skip("needs the community-1 model in the HF cache and WITNIX_POC");
        var dir = Path.Combine(Directory.GetDirectories(snapshots)[0], "plda");
        var plda = new Plda(Path.Combine(dir, "xvec_transform.npz"), Path.Combine(dir, "plda.npz"));

        // reference: the PoC's vbx-plda.bin holds pyannote's mean1, mean2, lda, mu, tr, phi
        using var r = new BinaryReader(File.OpenRead(Path.Combine(poc, "models", "vbx-plda.bin")));
        for (var k = 0; k < 5; k++) Skip(r);
        var phi = Vec(r);
        Assert.Equal(phi.Length, plda.Phi.Length);
        for (var i = 0; i < phi.Length; i++) Assert.True(Math.Abs(phi[i] - plda.Phi[i]) <= 1e-6 * Math.Max(1, phi[i]), $"phi[{i}] {phi[i]} vs {plda.Phi[i]}");

        // transformed vectors agree up to the sign of each eigenvector
        var input = File.ReadAllBytes(Path.Combine(poc, "models", "vbx-plda.bin.check_in.npy"));
        var output = File.ReadAllBytes(Path.Combine(poc, "models", "vbx-plda.bin.check_out.npy"));
        var x = Witnix.Core.IO.Npz.ReadNpy(input);
        var y = Witnix.Core.IO.Npz.ReadNpy(output);
        var rows = x.Shape[0];
        for (var t = 0; t < rows; t++)
        {
            var v = x.Numbers!.Skip(t * 256).Take(256).Select(d => (float)d).ToArray();
            var got = plda.Transform(v);
            for (var j = 0; j < got.Length; j++)
                Assert.True(Math.Abs(Math.Abs(got[j]) - Math.Abs(y.Numbers![t * got.Length + j])) < 1e-4, $"row {t} dim {j}");
        }
    }

    static (int, int, int) Header(BinaryReader r) => (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());

    static void Skip(BinaryReader r)
    {
        var (nd, a, b) = Header(r);
        r.BaseStream.Seek((long)(nd == 1 ? a : a * b) * 8, SeekOrigin.Current);
    }

    static double[] Vec(BinaryReader r)
    {
        var (_, n, _) = Header(r);
        return Enumerable.Range(0, n).Select(_ => r.ReadDouble()).ToArray();
    }
}

public class MaxSpeakersTests
{
    [Fact]
    public void The_most_similar_speakers_merge_down_to_the_maximum()
    {
        float[][] centroids = [[1, 0, 0], [0.9f, 0.1f, 0], [0, 1, 0], [0, 0, 1]];
        var merged = Diarizer.MergeClosest(centroids, 3);
        Assert.Equal(3, merged.Length);
        Assert.Equal(0.95f, merged[0][0], 3); // the two near [1,0,0] became one
        Assert.Equal(2, Diarizer.MergeClosest(centroids, 2).Length);
    }
}
