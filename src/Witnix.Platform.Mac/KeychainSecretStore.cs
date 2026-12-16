using Witnix.Core.Settings;

namespace Witnix.Platform.Mac;

/// Secrets in the user's login Keychain (generic passwords).
public sealed class KeychainSecretStore : ISecretStore
{
    const int ItemNotFound = -25300;

    public string? Get(string name)
    {
        var status = Native.SecretGet(name, out var value);
        if (status == ItemNotFound) return null;
        Check(status);
        return Native.Take(value);
    }

    public void Set(string name, string value) => Check(Native.SecretSet(name, value));

    public void Delete(string name) => Check(Native.SecretDelete(name));

    static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"The Keychain refused the operation ({status}).");
    }
}
