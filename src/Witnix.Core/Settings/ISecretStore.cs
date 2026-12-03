namespace Witnix.Core.Settings;

/// Where secrets (the Hugging Face token) live: the OS credential store, never a settings file.
public interface ISecretStore
{
    string? Get(string name);
    void Set(string name, string value);
    void Delete(string name);
}

public static class SecretNames
{
    public const string HuggingFaceToken = "Witnix/huggingface-token";
}
