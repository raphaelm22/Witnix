namespace Witnix.Inference.Diarization;

/// The little dense linear algebra the PLDA setup needs (matrices of 128 x 128, once per load).
static class LinAlg
{
    /// Lower-triangular L with A = L Lᵀ, for a symmetric positive-definite A.
    public static double[,] Cholesky(double[,] a)
    {
        var n = a.GetLength(0);
        var l = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j <= i; j++)
            {
                var s = a[i, j];
                for (var k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                if (i == j)
                {
                    if (s <= 0) throw new ArithmeticException("matrix is not positive definite");
                    l[i, i] = Math.Sqrt(s);
                }
                else l[i, j] = s / l[j, j];
            }
        return l;
    }

    /// L⁻¹ for a lower-triangular L.
    public static double[,] InverseLower(double[,] l)
    {
        var n = l.GetLength(0);
        var inv = new double[n, n];
        for (var c = 0; c < n; c++)
        {
            inv[c, c] = 1 / l[c, c];
            for (var r = c + 1; r < n; r++)
            {
                double s = 0;
                for (var k = c; k < r; k++) s -= l[r, k] * inv[k, c];
                inv[r, c] = s / l[r, r];
            }
        }
        return inv;
    }

    /// A⁻¹ for a symmetric positive-definite A, through Cholesky: A⁻¹ = L⁻ᵀ L⁻¹.
    public static double[,] InverseSpd(double[,] a)
    {
        var li = InverseLower(Cholesky(a));
        var n = a.GetLength(0);
        var inv = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j <= i; j++)
            {
                double s = 0;
                for (var k = i; k < n; k++) s += li[k, i] * li[k, j];
                inv[i, j] = inv[j, i] = s;
            }
        return inv;
    }

    /// Solves B v = λ W v for symmetric B and symmetric positive-definite W, as scipy's
    /// eigh(B, W): eigenvalues ascending, eigenvectors (columns) with Vᵀ W V = I.
    public static (double[] Values, double[,] Vectors) GeneralizedEigenSymmetric(double[,] b, double[,] w)
    {
        var n = b.GetLength(0);
        var li = InverseLower(Cholesky(w));
        // C = L⁻¹ B L⁻ᵀ
        var t = Multiply(li, b);
        var c = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double s = 0;
                for (var k = 0; k < n; k++) s += t[i, k] * li[j, k];
                c[i, j] = s;
            }
        var (values, u) = JacobiEigen(c);
        // V = L⁻ᵀ U
        var v = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double s = 0;
                for (var k = i; k < n; k++) s += li[k, i] * u[k, j];
                v[i, j] = s;
            }
        var order = Enumerable.Range(0, n).OrderBy(i => values[i]).ToArray();
        var sortedValues = order.Select(i => values[i]).ToArray();
        var sortedVectors = new double[n, n];
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++) sortedVectors[i, j] = v[i, order[j]];
        return (sortedValues, sortedVectors);
    }

    /// Cyclic Jacobi eigenvalue algorithm for a symmetric matrix: (eigenvalues, eigenvectors as columns).
    public static (double[] Values, double[,] Vectors) JacobiEigen(double[,] input)
    {
        var n = input.GetLength(0);
        var a = (double[,])input.Clone();
        var v = new double[n, n];
        for (var i = 0; i < n; i++) v[i, i] = 1;
        for (var sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++) off += a[p, q] * a[p, q];
            if (off < 1e-26) break;
            for (var p = 0; p < n; p++)
                for (var q = p + 1; q < n; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    var tt = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) tt = 1;
                    var cs = 1 / Math.Sqrt(tt * tt + 1);
                    var sn = tt * cs;
                    for (var k = 0; k < n; k++)
                    {
                        var akp = a[k, p];
                        var akq = a[k, q];
                        a[k, p] = cs * akp - sn * akq;
                        a[k, q] = sn * akp + cs * akq;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        var apk = a[p, k];
                        var aqk = a[q, k];
                        a[p, k] = cs * apk - sn * aqk;
                        a[q, k] = sn * apk + cs * aqk;
                    }
                    for (var k = 0; k < n; k++)
                    {
                        var vkp = v[k, p];
                        var vkq = v[k, q];
                        v[k, p] = cs * vkp - sn * vkq;
                        v[k, q] = sn * vkp + cs * vkq;
                    }
                }
        }
        var values = new double[n];
        for (var i = 0; i < n; i++) values[i] = a[i, i];
        return (values, v);
    }

    static double[,] Multiply(double[,] x, double[,] y)
    {
        int n = x.GetLength(0), m = y.GetLength(1), k = x.GetLength(1);
        var r = new double[n, m];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < m; j++)
            {
                double s = 0;
                for (var t = 0; t < k; t++) s += x[i, t] * y[t, j];
                r[i, j] = s;
            }
        return r;
    }
}
