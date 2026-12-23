namespace Witnix.Host;

/// Where deleted recordings go: the Recycle Bin, or the Trash on macOS.
interface IRecycleBin
{
    /// False when the system would delete some of these folders or files for good instead (no bin
    /// there, or too big together). `batch` is what one request has already put towards the bin,
    /// all on one volume: what fits is added to it.
    bool CanRecycle(IReadOnlyList<string> paths, ref long batch);

    /// Moves a folder or file, as one item, to the bin. False when the shell would not be able to: then
    /// nothing has changed. Throws IOException when it fails (a file in use).
    bool Recycle(string directory);
}

/// No bin: every delete has to be confirmed as a permanent one.
sealed class NoRecycleBin : IRecycleBin
{
    public bool CanRecycle(IReadOnlyList<string> paths, ref long batch) => false;
    public bool Recycle(string directory) => false;
}

static class RecycleBinExtensions
{
    public static bool CanRecycle(this IRecycleBin bin, string path)
    {
        long batch = 0;
        return bin.CanRecycle([path], ref batch);
    }
}
