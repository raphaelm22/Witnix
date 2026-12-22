namespace Witnix.Host;

/// Where deleted recordings go: the Recycle Bin, or the Trash on macOS.
interface IRecycleBin
{
    /// False when the system would delete the folder or file for good instead (no bin there, or too big).
    bool CanRecycle(string directory);

    /// Moves a folder or file, as one item, to the bin. False when the shell would not be able to: then
    /// nothing has changed. Throws IOException when it fails (a file in use).
    bool Recycle(string directory);
}

/// No bin: every delete has to be confirmed as a permanent one.
sealed class NoRecycleBin : IRecycleBin
{
    public bool CanRecycle(string directory) => false;
    public bool Recycle(string directory) => false;
}
