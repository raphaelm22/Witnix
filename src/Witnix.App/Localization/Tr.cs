using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;

namespace Witnix.App.Localization;

/// The UI's texts, from one JSON file per language in Assets/i18n ("pt-BR.json", "en.json"…).
/// Adding a language is adding a file: it is found at startup and listed in the settings. A key
/// missing from a language falls back to English, then to the key itself.
public sealed class Tr
{
    const string Folder = "avares://Witnix/Assets/i18n/";
    const string Fallback = "en";


    readonly Dictionary<string, Dictionary<string, string>> languages = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Action> listeners = [];
    Dictionary<string, string> current = [];
    Dictionary<string, string> fallback = [];

    /// The language in use ("pt-BR"), and its culture for dates and numbers.
    public string Language { get; private set; } = Fallback;
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(Fallback);

    // after Culture: static initializers run in order, and the constructor sets Culture
    public static Tr Instance { get; } = new();

    /// (code, name in that language), for the settings.
    public IReadOnlyList<(string Code, string Name)> Available =>
        languages.Select(kv => (kv.Key, kv.Value.GetValueOrDefault("_language", kv.Key))).OrderBy(l => l.Item2, StringComparer.CurrentCulture).ToList();

    /// Raised after the language changes; texts bound with {l:T} update by themselves.
    public event Action? Changed;

    Tr()
    {
        foreach (var uri in AssetLoader.GetAssets(new Uri(Folder), null))
        {
            var name = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
            using var stream = AssetLoader.Open(uri);
            using var doc = JsonDocument.Parse(stream);
            languages[name] = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
            // "key.mac": what the key says on macOS (the Trash, the Keychain, Cmd)
            if (OperatingSystem.IsMacOS())
                foreach (var (key, text) in languages[name].Where(t => t.Key.EndsWith(".mac", StringComparison.Ordinal)).ToList())
                    languages[name][key[..^4]] = text;
        }
        fallback = languages.GetValueOrDefault(Fallback) ?? [];
        Use(null);
    }

    /// A language code, or null for the Windows display language (English when there is no
    /// file for it). "pt-PT" with only "pt-BR.json" takes pt-BR: same language first.
    public void Use(string? code)
    {
        var wanted = code ?? CultureInfo.CurrentUICulture.Name;
        var chosen = languages.Keys.FirstOrDefault(k => string.Equals(k, wanted, StringComparison.OrdinalIgnoreCase))
                     ?? languages.Keys.FirstOrDefault(k => string.Equals(k.Split('-')[0], wanted.Split('-')[0], StringComparison.OrdinalIgnoreCase))
                     ?? Fallback;
        Language = chosen;
        current = languages.GetValueOrDefault(chosen) ?? fallback;
        Culture = CultureInfo.GetCultureInfo(chosen);
        Action[] notify;
        lock (listeners) notify = listeners.ToArray();
        foreach (var l in notify) l();
        Changed?.Invoke();
    }

    public string this[string key] => current.TryGetValue(key, out var v) || fallback.TryGetValue(key, out v) ? v : key;

    public static string Get(string key) => Instance[key];

    /// A text with {0}-style placeholders, formatted in the language's culture.
    public static string Format(string key, params object?[] args) => string.Format(Culture, Instance[key], args);

    /// "1 gravação" / "3 gravações": the key's ".one" or ".other" form.
    public static string Plural(string key, long count) => Format(count == 1 ? key + ".one" : key + ".other", count);

    /// The text of a key, now and after every language change.
    public IObservable<string> Observe(string key) => new Text(this, key);

    sealed class Text(Tr tr, string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            void Push() => observer.OnNext(tr[key]);
            lock (tr.listeners) tr.listeners.Add(Push);
            Push();
            return new Unsubscribe(() => { lock (tr.listeners) tr.listeners.Remove(Push); });
        }
    }

    sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

/// {l:T Key} in XAML: the key's text, updated when the language changes.
public sealed class T(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Tr.Instance.Observe(Key).ToBinding();
}
