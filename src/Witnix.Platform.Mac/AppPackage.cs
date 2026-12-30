namespace Witnix.Platform.Mac;

/// The app bundle (Witnix.app) this process runs from.
public static class AppPackage
{
    public const string BundleId = "io.github.raphaelm22.witnix";

    /// There is no store build on macOS.
    public static bool IsPackaged => false;

    public static string? PrivateAppData => null;
    public const string McpAlias = "Witnix.Mcp";
    public static string AliasPath(string alias) => Path.Combine(AppContext.BaseDirectory, alias);

    /// Witnix.app's folder, or null for a development build run from its output folder.
    public static string? Bundle
    {
        get
        {
            var contents = Directory.GetParent(AppContext.BaseDirectory.TrimEnd('/')); // <bundle>/Contents/MacOS
            return contents is { Name: "Contents", Parent: { Extension: ".app" } app } ? app.FullName : null;
        }
    }
}

/// What macOS lets Witnix do.
public static class Permissions
{
    public static (bool Microphone, bool Accessibility, bool ScreenRecording) State()
    {
        var bits = Native.Permissions();
        return ((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0);
    }

    /// Shows macOS' request for Accessibility (the names of Teams' meetings, and their end) when
    /// it is not allowed yet.
    public static void RequestAccessibility() => Native.RequestAccessibility();
}
