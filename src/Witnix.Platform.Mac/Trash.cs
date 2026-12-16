namespace Witnix.Platform.Mac;

public static class Trash
{
    /// Moves the folder, as one item, to the Trash. Throws IOException when it cannot.
    public static void Move(string directory)
    {
        if (Native.Trash(Path.GetFullPath(directory), out var error) == 0)
            throw new IOException("It could not be moved to the Trash: " + Native.Take(error));
    }

    /// Whether the folder's volume has a Trash: network ones do not.
    public static bool Available(string directory)
    {
        try
        {
            var path = Path.GetFullPath(directory);
            var volume = DriveInfo.GetDrives().Where(d => path == d.Name || path.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal)).MaxBy(d => d.Name.Length);
            return volume is { DriveType: not DriveType.Network };
        }
        catch (IOException)
        {
            return false;
        }
    }
}
