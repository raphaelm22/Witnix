using System.Runtime.InteropServices;

namespace Witnix.Platform.Windows;

/// Whether this process runs from an MSIX package (the Microsoft Store build) rather than from the
/// Velopack install. Packaged, the Store updates the app, and other programs reach its executables
/// through execution aliases, because the package folder changes with every version.
public static partial class AppPackage
{
    const int AppModelErrorNoPackage = 15700;
    const int ErrorInsufficientBuffer = 122;

    public static bool IsPackaged { get; } = Detect();

    /// The alias the package declares for the MCP server: a stable path in
    /// %LocalAppData%\Microsoft\WindowsApps that AI tools can be given.
    public const string McpAlias = "witnix-mcp.exe";

    public static string AliasPath(string alias) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", alias);

    /// Where Windows keeps what the package creates under the roaming AppData instead of there, for
    /// the package alone to see; null when not packaged.
    public static string? PrivateAppData { get; } = FamilyName() is { } family
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family, "LocalCache", "Roaming")
        : null;

    static string? FamilyName()
    {
        if (!IsPackaged) return null;
        uint length = 0;
        GetCurrentPackageFamilyName(ref length, null);
        var name = new char[length];
        // the length counts the null at the end
        return GetCurrentPackageFamilyName(ref length, name) == 0 && length > 1 ? new string(name, 0, (int)length - 1) : null;
    }

    static bool Detect()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(8)) return false;
        uint length = 0;
        // with no buffer: ERROR_INSUFFICIENT_BUFFER when packaged, APPMODEL_ERROR_NO_PACKAGE otherwise
        var result = GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result != AppModelErrorNoPackage && (result == ErrorInsufficientBuffer || length > 0);
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetCurrentPackageFamilyName(ref uint packageFamilyNameLength, [Out] char[]? packageFamilyName);
}
