namespace Witnix.Core.IO;

/// For files other programs open for a moment: tries again, for about a second in all.
static class Retry
{
    public static T WhileHeld<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                && e is not (FileNotFoundException or DirectoryNotFoundException) && attempt < 10)
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }
}
