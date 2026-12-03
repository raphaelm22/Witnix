using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Witnix.Core.IO;

/// Reads numpy .npz archives (a zip of .npy files), as written by np.savez. Supports
/// little-endian float32/float64/int32/int64 and unicode string arrays in C order.
public static partial class Npz
{
    public sealed record Array(int[] Shape, double[]? Numbers, string[]? Strings)
    {
        public int Length => Shape.Aggregate(1, (a, b) => a * b);

        /// A 2-D array as [rows, cols].
        public double[,] Matrix()
        {
            if (Shape.Length != 2 || Numbers is null) throw new InvalidDataException($"not a numeric matrix: shape [{string.Join(",", Shape)}]");
            var m = new double[Shape[0], Shape[1]];
            Buffer.BlockCopy(Numbers, 0, m, 0, Numbers.Length * sizeof(double));
            return m;
        }

        public double[] Vector() => Numbers ?? throw new InvalidDataException("not a numeric array");
    }

    /// Writes arrays as np.savez does (uncompressed zip of .npy files): float32 matrices from
    /// Floats, unicode string arrays from Strings. Atomic.
    public static void Write(string path, IReadOnlyDictionary<string, object> arrays)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, value) in arrays)
            {
                var entry = zip.CreateEntry(name + ".npy", CompressionLevel.NoCompression);
                using var s = entry.Open();
                var bytes = value switch
                {
                    float[][] m => NpyFloat32(m),
                    string[] t => NpyUnicode(t, [t.Length]),
                    string t => NpyUnicode([t], []),
                    _ => throw new ArgumentException($"unsupported array type for {name}"),
                };
                s.Write(bytes);
            }
        }
        AtomicFile.WriteAllBytes(path, ms.ToArray());
    }

    static byte[] NpyFloat32(float[][] m)
    {
        var cols = m.Length == 0 ? 0 : m[0].Length;
        var data = new byte[m.Length * cols * 4];
        for (var i = 0; i < m.Length; i++) Buffer.BlockCopy(m[i], 0, data, i * cols * 4, cols * 4);
        return Npy("<f4", [m.Length, cols], data);
    }

    static byte[] NpyUnicode(string[] t, int[] shape)
    {
        var chars = Math.Max(1, t.Max(x => (int?)x.Length) ?? 1);
        var data = new byte[t.Length * chars * 4];
        for (var i = 0; i < t.Length; i++) Encoding.UTF32.GetBytes(t[i]).CopyTo(data, i * chars * 4);
        return Npy("<U" + chars, shape, data);
    }

    static byte[] Npy(string descr, int[] shape, byte[] data)
    {
        var shapeText = shape.Length switch { 0 => "()", 1 => $"({shape[0]},)", _ => $"({string.Join(", ", shape)})" };
        var header = $"{{'descr': '{descr}', 'fortran_order': False, 'shape': {shapeText}, }}";
        // magic (6) + version (2) + length (2) + header, padded with spaces to 64 and ending in a newline
        var total = 10 + header.Length + 1;
        header += new string(' ', (64 - total % 64) % 64) + "\n";
        var bytes = new byte[10 + header.Length + data.Length];
        bytes[0] = 0x93;
        Encoding.ASCII.GetBytes("NUMPY").CopyTo(bytes, 1);
        bytes[6] = 1;
        BitConverter.GetBytes((ushort)header.Length).CopyTo(bytes, 8);
        Encoding.Latin1.GetBytes(header).CopyTo(bytes, 10);
        data.CopyTo(bytes, 10 + header.Length);
        return bytes;
    }

    public static Dictionary<string, Array> Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var result = new Dictionary<string, Array>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entry.Name.EndsWith(".npy", StringComparison.Ordinal)) continue;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            result[entry.Name[..^4]] = ReadNpy(ms.ToArray());
        }
        return result;
    }

    public static Array ReadNpy(byte[] bytes)
    {
        if (bytes.Length < 10 || bytes[0] != 0x93 || Encoding.ASCII.GetString(bytes, 1, 5) != "NUMPY")
            throw new InvalidDataException("not a .npy file");
        var major = bytes[6];
        int headerLen, offset;
        if (major == 1) { headerLen = BitConverter.ToUInt16(bytes, 8); offset = 10; }
        else { headerLen = (int)BitConverter.ToUInt32(bytes, 8); offset = 12; }
        var header = Encoding.Latin1.GetString(bytes, offset, headerLen);
        var data = bytes.AsSpan(offset + headerLen);

        var descr = DescrRegex().Match(header).Groups[1].Value;
        if (FortranRegex().Match(header).Groups[1].Value == "True") throw new InvalidDataException("Fortran-order arrays are not supported");
        var shapeText = ShapeRegex().Match(header).Groups[1].Value;
        var shape = shapeText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
        var count = shape.Aggregate(1, (a, b) => a * b);

        if (descr.StartsWith("<U", StringComparison.Ordinal))
        {
            var chars = int.Parse(descr[2..]);
            var strings = new string[count];
            for (var i = 0; i < count; i++)
                strings[i] = Encoding.UTF32.GetString(data.Slice(i * chars * 4, chars * 4)).TrimEnd('\0');
            return new Array(shape, null, strings);
        }
        var numbers = new double[count];
        switch (descr)
        {
            case "<f8": for (var i = 0; i < count; i++) numbers[i] = BitConverter.ToDouble(data.Slice(i * 8, 8)); break;
            case "<f4": for (var i = 0; i < count; i++) numbers[i] = BitConverter.ToSingle(data.Slice(i * 4, 4)); break;
            case "<i8": for (var i = 0; i < count; i++) numbers[i] = BitConverter.ToInt64(data.Slice(i * 8, 8)); break;
            case "<i4": for (var i = 0; i < count; i++) numbers[i] = BitConverter.ToInt32(data.Slice(i * 4, 4)); break;
            default: throw new InvalidDataException($"unsupported dtype {descr}");
        }
        return new Array(shape, numbers, null);
    }

    [GeneratedRegex(@"'descr':\s*'([^']+)'")]
    private static partial Regex DescrRegex();
    [GeneratedRegex(@"'fortran_order':\s*(True|False)")]
    private static partial Regex FortranRegex();
    [GeneratedRegex(@"'shape':\s*\(([^)]*)\)")]
    private static partial Regex ShapeRegex();
}
