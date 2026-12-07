using System.Numerics;

namespace Witnix.Inference.Diarization;

/// pyannote community-1's clustering: AHC (centroid linkage, euclidean on unit vectors,
/// threshold 0.6) initialises VBx in the PLDA space (Fa 0.07, Fb 0.8, up to 20 iterations).
/// Plain AHC alone got the speaker count wrong in 2 of 3 real meetings; VBx did not.
/// Matrices are flat and row-major, inner loops SIMD, rows in parallel: a 2 h meeting has
/// ~5000 embeddings and AHC leaves a few hundred clusters for VBx to start from.
public static class Vbx
{
    public const double AhcThreshold = 0.6, Fa = 0.07, Fb = 0.8;
    const int MaxIterations = 20;

    /// Clusters raw embeddings; returns the centroids (raw embedding space, gamma-weighted
    /// mean of the embeddings) of the speakers VBx kept.
    public static float[][] Cluster(float[][] raw, Plda plda)
    {
        var n = raw.Length;
        if (n < 2) return n == 0 ? [] : [raw[0]];
        var init = Ahc(raw.Select(Unit).ToArray(), AhcThreshold);
        var S = init.Max() + 1;
        var phi = plda.Phi;
        var D = phi.Length;
        var sqrtPhi = phi.Select(Math.Sqrt).ToArray();

        // rho (n x D) = X * sqrt(phi); G = -0.5 (|x|² + D log 2π)
        var rho = new double[n * D];
        var G = new double[n];
        Parallel.For(0, n, t =>
        {
            var x = plda.Transform(raw[t]);
            var row = rho.AsSpan(t * D, D);
            for (var d = 0; d < D; d++) row[d] = x[d] * sqrtPhi[d];
            G[t] = -0.5 * (Dot(x, x) + D * Math.Log(2 * Math.PI));
        });

        // gamma (n x S) init: softmax(one-hot * 7)
        var gamma = new double[n * S];
        var z = Math.Exp(7) + (S - 1);
        for (var t = 0; t < n; t++)
            for (var s = 0; s < S; s++) gamma[t * S + s] = (s == init[t] ? Math.Exp(7) : 1) / z;
        var pi = Enumerable.Repeat(1.0 / S, S).ToArray();
        var invL = new double[S * D];
        var alpha = new double[S * D];
        var constS = new double[S];
        var lpi = new double[S];
        var lpx = new double[n];
        double? prev = null;
        for (var it = 0; it < MaxIterations; it++)
        {
            // per speaker: invL, alpha = Fa/Fb invL (gammaᵀ rho), constS
            Parallel.For(0, S, s =>
            {
                double gs = 0;
                var acc = new double[D];
                for (var t = 0; t < n; t++)
                {
                    var g = gamma[t * S + s];
                    gs += g;
                    Axpy(g, rho.AsSpan(t * D, D), acc);
                }
                var il = invL.AsSpan(s * D, D);
                var al = alpha.AsSpan(s * D, D);
                double c = 0;
                for (var d = 0; d < D; d++)
                {
                    il[d] = 1 / (1 + Fa / Fb * gs * phi[d]);
                    al[d] = Fa / Fb * il[d] * acc[d];
                    c += (il[d] + al[d] * al[d]) * phi[d];
                }
                constS[s] = c;
            });
            for (var s = 0; s < S; s++) lpi[s] = Math.Log(pi[s] + 1e-8);

            // per embedding: log p(x_t | s), responsibilities and log p(x_t)
            Parallel.For(0, n, () => new double[S], (t, _, logp) =>
            {
                var r = rho.AsSpan(t * D, D);
                var max = double.MinValue;
                for (var s = 0; s < S; s++)
                {
                    logp[s] = Fa * (Dot(r, alpha.AsSpan(s * D, D)) - 0.5 * constS[s] + G[t]) + lpi[s];
                    if (logp[s] > max) max = logp[s];
                }
                double sum = 0;
                for (var s = 0; s < S; s++) sum += Math.Exp(logp[s] - max);
                var l = max + Math.Log(sum);
                lpx[t] = l;
                var gRow = gamma.AsSpan(t * S, S);
                for (var s = 0; s < S; s++) gRow[s] = Math.Exp(logp[s] - l);
                return logp;
            }, _ => { });
            double total = 0;
            for (var t = 0; t < n; t++) total += lpx[t];

            Array.Clear(pi);
            for (var t = 0; t < n; t++)
                for (var s = 0; s < S; s++) pi[s] += gamma[t * S + s];
            var piSum = pi.Sum();
            for (var s = 0; s < S; s++) pi[s] /= piSum;
            double reg = 0;
            for (var i = 0; i < S * D; i++) reg += Math.Log(invL[i]) - invL[i] - alpha[i] * alpha[i] + 1;
            var elbo = total + Fb * 0.5 * reg;
            if (prev is { } p0 && elbo - p0 < 1e-4) break;
            prev = elbo;
        }

        var kept = Enumerable.Range(0, S).Where(s => pi[s] > 1e-7).ToArray();
        var dim = raw[0].Length;
        return kept.AsParallel().AsOrdered().Select(s =>
        {
            var c = new double[dim];
            double w = 0;
            for (var t = 0; t < n; t++)
            {
                var g = gamma[t * S + s];
                w += g;
                for (var d = 0; d < dim; d++) c[d] += g * raw[t][d];
            }
            return c.Select(v => (float)(v / w)).ToArray();
        }).ToArray();
    }

    /// scipy linkage(method="centroid", metric="euclidean") + fcluster(t, "distance"): merges
    /// update distances with scipy's Lance-Williams formula, nearest neighbours are cached.
    internal static int[] Ahc(double[][] x, double threshold)
    {
        var n = x.Length;
        var size = Enumerable.Repeat(1, n).ToArray();
        var alive = Enumerable.Repeat(true, n).ToArray();
        var parent = Enumerable.Range(0, n).ToArray();
        var dist = new double[n][];
        Parallel.For(0, n, i =>
        {
            var row = dist[i] = new double[n];
            for (var j = 0; j < n; j++) row[j] = i == j ? double.MaxValue : Math.Sqrt(SquaredDistance(x[i], x[j]));
        });
        var nearest = new int[n];
        Parallel.For(0, n, i => nearest[i] = ArgMin(dist[i], alive, i));
        while (true)
        {
            int a = -1;
            var best = double.MaxValue;
            for (var i = 0; i < n; i++)
                if (alive[i] && nearest[i] >= 0 && dist[i][nearest[i]] < best)
                {
                    best = dist[i][nearest[i]];
                    a = i;
                }
            if (a < 0 || best > threshold) break;
            var b = nearest[a];
            double na = size[a], nb = size[b], dab = dist[a][b];
            alive[b] = false;
            parent[b] = a;
            for (var j = 0; j < n; j++)
            {
                if (!alive[j] || j == a) continue;
                // scipy _hierarchy_distance_update.pxi _centroid
                double daj = dist[a][j], dbj = dist[b][j];
                var d2 = (na * daj * daj + nb * dbj * dbj - na * nb * dab * dab / (na + nb)) / (na + nb);
                dist[a][j] = dist[j][a] = Math.Sqrt(Math.Max(0, d2));
            }
            size[a] += size[b];
            nearest[a] = ArgMin(dist[a], alive, a);
            Parallel.For(0, n, j =>
            {
                if (!alive[j] || j == a) return;
                if (nearest[j] == a || nearest[j] == b) nearest[j] = ArgMin(dist[j], alive, j);
                else if (dist[j][a] < dist[j][nearest[j]]) nearest[j] = a;
            });
        }
        int Root(int i)
        {
            while (parent[i] != i) i = parent[i];
            return i;
        }
        var relabel = new Dictionary<int, int>();
        return Enumerable.Range(0, n).Select(i =>
        {
            var r = Root(i);
            return relabel.TryGetValue(r, out var l) ? l : relabel[r] = relabel.Count;
        }).ToArray();
    }

    static double SquaredDistance(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var acc = Vector<double>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<double>.Count; i += Vector<double>.Count)
        {
            var d = new Vector<double>(a[i..]) - new Vector<double>(b[i..]);
            acc += d * d;
        }
        var s = Vector.Sum(acc);
        for (; i < a.Length; i++) s += (a[i] - b[i]) * (a[i] - b[i]);
        return s;
    }

    static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var acc = Vector<double>.Zero;
        var i = 0;
        for (; i <= a.Length - Vector<double>.Count; i += Vector<double>.Count)
            acc += new Vector<double>(a[i..]) * new Vector<double>(b[i..]);
        var s = Vector.Sum(acc);
        for (; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    /// y += g x
    static void Axpy(double g, ReadOnlySpan<double> x, Span<double> y)
    {
        var vg = new Vector<double>(g);
        var i = 0;
        for (; i <= x.Length - Vector<double>.Count; i += Vector<double>.Count)
            (new Vector<double>(y[i..]) + vg * new Vector<double>(x[i..])).CopyTo(y[i..]);
        for (; i < x.Length; i++) y[i] += g * x[i];
    }

    static int ArgMin(double[] row, bool[] alive, int self)
    {
        int best = -1;
        var v = double.MaxValue;
        for (var j = 0; j < row.Length; j++)
            if (j != self && alive[j] && row[j] < v)
            {
                v = row[j];
                best = j;
            }
        return best;
    }

    static double[] Unit(float[] v)
    {
        var a = v.Select(x => (double)x).ToArray();
        var norm = Math.Sqrt(a.Sum(x => x * x));
        for (var i = 0; i < a.Length; i++) a[i] /= norm;
        return a;
    }
}
