namespace Witnix.Host;

/// The user's Trash. It has no size limit; network volumes have none.
sealed class MacTrash : IRecycleBin
{
    public bool CanRecycle(string directory) => Native.Trash.Available(directory);

    public bool Recycle(string directory)
    {
        Native.Trash.Move(directory);
        return true;
    }
}
