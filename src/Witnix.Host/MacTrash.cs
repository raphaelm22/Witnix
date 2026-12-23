namespace Witnix.Host;

/// The user's Trash. It has no size limit; network volumes have none.
sealed class MacTrash : IRecycleBin
{
    public bool CanRecycle(IReadOnlyList<string> paths, ref long batch) => paths.All(Native.Trash.Available);

    public bool Recycle(string directory)
    {
        Native.Trash.Move(directory);
        return true;
    }
}
