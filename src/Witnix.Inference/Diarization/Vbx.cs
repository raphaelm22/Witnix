namespace Witnix.Inference.Diarization;

/// pyannote community-1's clustering: AHC (centroid linkage, euclidean on unit vectors,
/// threshold 0.6) initialises VBx in the PLDA space (Fa 0.07, Fb 0.8, up to 20 iterations).
/// Plain AHC alone got the speaker count wrong in 2 of 3 real meetings; VBx did not.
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
        var X = raw.Select(r => plda.Transform(r)).ToArray();
        var phi = plda.Phi;
        var D = phi.Length;

        // gamma init: softmax(one-hot * 7)
        var gamma = new double[n, S];
        for (var t = 0; t < n; t++)
        {
            var z = Math.Exp(7) + (S - 1);
            for (var s = 0; s < S; s++) gamma[t, s] = (s == init[t] ? Math.Exp(7) : 1) / z;
        }
        var pi = Enumerable.Repeat(1.0 / S, S).ToArray();
        var G = new double[n];
        var rho = new double[n, D];
        for (var t = 0; t < n; t++)
        {
            double sq = 0;
            for (var d = 0; d < D; d++)
            {
                sq += X[t][d] * X[t][d];
                rho[t, d] = X[t][d] * Math.Sqrt(phi[d]);
            }
            G[t] = -0.5 * (sq + D * Math.Log(2 * Math.PI));
        }
        double? prev = null;
        for (var it = 0; it < MaxIterations; it++)
        {
            var invL = new double[S, D];
            var alpha = new double[S, D];
            for (var s = 0; s < S; s++)
            {
                double gs = 0;
                for (var t = 0; t < n; t++) gs += gamma[t, s];
                for (var d = 0; d < D; d++)
                {
                    invL[s, d] = 1 / (1 + Fa / Fb * gs * phi[d]);
                    double acc = 0;
                    for (var t = 0; t < n; t++) acc += gamma[t, s] * rho[t, d];
                    alpha[s, d] = Fa / Fb * invL[s, d] * acc;
                }
            }
            var constS = new double[S];
            for (var s = 0; s < S; s++)
            {
                double c = 0;
                for (var d = 0; d < D; d++) c += (invL[s, d] + alpha[s, d] * alpha[s, d]) * phi[d];
                constS[s] = c;
            }
            var lpi = pi.Select(p => Math.Log(p + 1e-8)).ToArray();
            double total = 0;
            var logp = new double[S];
            for (var t = 0; t < n; t++)
            {
                var max = double.MinValue;
                for (var s = 0; s < S; s++)
                {
                    double dot = 0;
                    for (var d = 0; d < D; d++) dot += rho[t, d] * alpha[s, d];
                    logp[s] = Fa * (dot - 0.5 * constS[s] + G[t]) + lpi[s];
                    if (logp[s] > max) max = logp[s];
                }
                double sum = 0;
                for (var s = 0; s < S; s++) sum += Math.Exp(logp[s] - max);
                var lpx = max + Math.Log(sum);
                total += lpx;
                for (var s = 0; s < S; s++) gamma[t, s] = Math.Exp(logp[s] - lpx);
            }
            var piSum = 0.0;
            for (var s = 0; s < S; s++)
            {
                pi[s] = 0;
                for (var t = 0; t < n; t++) pi[s] += gamma[t, s];
                piSum += pi[s];
            }
            for (var s = 0; s < S; s++) pi[s] /= piSum;
            double reg = 0;
            for (var s = 0; s < S; s++)
                for (var d = 0; d < D; d++) reg += Math.Log(invL[s, d]) - invL[s, d] - alpha[s, d] * alpha[s, d] + 1;
            var elbo = total + Fb * 0.5 * reg;
            if (prev is { } p0 && elbo - p0 < 1e-4) break;
            prev = elbo;
        }

        var kept = Enumerable.Range(0, S).Where(s => pi[s] > 1e-7).ToArray();
        var dim = raw[0].Length;
        return kept.Select(s =>
        {
            var c = new double[dim];
            double w = 0;
            for (var t = 0; t < n; t++)
            {
                w += gamma[t, s];
                for (var d = 0; d < dim; d++) c[d] += gamma[t, s] * raw[t][d];
            }
            return c.Select(v => (float)(v / w)).ToArray();
        }).ToArray();
    }

    /// scipy linkage(method="centroid", metric="euclidean") + fcluster(t, "distance"), with a
    /// nearest-neighbour cache.
    internal static int[] Ahc(double[][] x, double threshold)
    {
        int n = x.Length, D = x[0].Length;
        var means = x.Select(v => (double[])v.Clone()).ToArray();
        var size = Enumerable.Repeat(1, n).ToArray();
        var alive = Enumerable.Repeat(true, n).ToArray();
        var parent = Enumerable.Range(0, n).ToArray();
        var dist = new double[n][];
        Parallel.For(0, n, i =>
        {
            dist[i] = new double[n];
            for (var j = 0; j < n; j++) dist[i][j] = i == j ? double.MaxValue : Euclid(means[i], means[j]);
        });
        var nearest = Enumerable.Range(0, n).Select(i => ArgMin(dist[i], alive, i)).ToArray();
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
            for (var d = 0; d < D; d++) means[a][d] = (means[a][d] * size[a] + means[b][d] * size[b]) / (size[a] + size[b]);
            size[a] += size[b];
            alive[b] = false;
            parent[b] = a;
            for (var j = 0; j < n; j++)
                if (alive[j] && j != a) dist[a][j] = dist[j][a] = Euclid(means[a], means[j]);
            nearest[a] = ArgMin(dist[a], alive, a);
            for (var j = 0; j < n; j++)
            {
                if (!alive[j] || j == a) continue;
                if (nearest[j] == a || nearest[j] == b) nearest[j] = ArgMin(dist[j], alive, j);
                else if (dist[j][a] < dist[j][nearest[j]]) nearest[j] = a;
            }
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

    static double Euclid(double[] a, double[] b)
    {
        double s = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var d = a[i] - b[i];
            s += d * d;
        }
        return Math.Sqrt(s);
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
