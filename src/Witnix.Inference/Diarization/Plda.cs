using Witnix.Core.IO;

namespace Witnix.Inference.Diarization;

/// pyannote community-1's PLDA (pyannote.audio.core.plda + utils.vbx.vbx_setup), built from
/// the model's plda/xvec_transform.npz and plda/plda.npz. Those files are gated on Hugging
/// Face, so they are downloaded with the user's token and transformed here.
public sealed class Plda
{
    public const int LdaDimension = 128;

    readonly double[] mean1, mean2, mu;
    readonly double[,] lda;   // (D, L)
    readonly double[,] tr;    // rows: eigenvectors, largest eigenvalue first

    /// Between-class covariance in the PLDA space (descending), truncated to LdaDimension.
    public double[] Phi { get; }

    public int InputDimension => mean1.Length;

    public Plda(string xvecTransformNpz, string pldaNpz)
    {
        var x = Npz.Read(xvecTransformNpz);
        mean1 = x["mean1"].Vector();
        mean2 = x["mean2"].Vector();
        lda = x["lda"].Matrix();
        var p = Npz.Read(pldaNpz);
        mu = p["mu"].Vector();
        var tr0 = p["tr"].Matrix();
        var psi0 = p["psi"].Vector();

        // within-class W = inv(tr0' tr0), between-class B = inv(tr0' diag(1/psi0) tr0)
        var n = psi0.Length;
        var wInv = new double[n, n];
        var bInv = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double sw = 0, sb = 0;
                for (var k = 0; k < tr0.GetLength(0); k++)
                {
                    sw += tr0[k, i] * tr0[k, j];
                    sb += tr0[k, i] * tr0[k, j] / psi0[k];
                }
                wInv[i, j] = sw;
                bInv[i, j] = sb;
            }
        var w = LinAlg.InverseSpd(wInv);
        var b = LinAlg.InverseSpd(bInv);

        // eigh(B, W): ascending eigenvalues, W-orthonormal eigenvectors; pyannote reverses both
        var (values, vectors) = LinAlg.GeneralizedEigenSymmetric(b, w);
        Phi = new double[Math.Min(LdaDimension, n)];
        tr = new double[n, n];
        for (var r = 0; r < n; r++)
        {
            var src = n - 1 - r;
            if (r < Phi.Length) Phi[r] = values[src];
            for (var c = 0; c < n; c++) tr[r, c] = vectors[c, src];
        }
    }

    /// x-vector (raw embedding) → PLDA space, LdaDimension values (pyannote PLDA.__call__).
    public double[] Transform(ReadOnlySpan<float> x)
    {
        int d = mean1.Length, l = mean2.Length;
        var a = new double[d];
        for (var i = 0; i < d; i++) a[i] = x[i] - mean1[i];
        Scale(a, Math.Sqrt(d) / Norm(a));
        var b = new double[l];
        for (var j = 0; j < l; j++)
        {
            double s = 0;
            for (var i = 0; i < d; i++) s += lda[i, j] * a[i];
            b[j] = s - mean2[j];
        }
        Scale(b, Math.Sqrt(l) / Norm(b));
        var outDim = Phi.Length;
        var f = new double[outDim];
        for (var j = 0; j < outDim; j++)
        {
            double s = 0;
            for (var i = 0; i < l; i++) s += (b[i] - mu[i]) * tr[j, i];
            f[j] = s;
        }
        return f;
    }

    static double Norm(double[] a) => Math.Sqrt(a.Sum(v => v * v));

    static void Scale(double[] a, double f)
    {
        for (var i = 0; i < a.Length; i++) a[i] *= f;
    }
}
