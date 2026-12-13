using Witnix.Core.Recordings;

namespace Witnix.Core.Search;

/// What the recordings list is narrowed to: words of a title or of a folder's name, people and
/// tags. Any of the people and any of the tags will do; each of the three groups asked must.
public sealed record ListFilter(string Text, IReadOnlyCollection<string> People, IReadOnlyCollection<string> Tags)
{
    readonly string text = TranscriptSearch.Fold(Text.Trim());

    // copies: what was asked stays as it was, whatever is done with the lists it came from
    public IReadOnlyCollection<string> People { get; } = [.. People];
    public IReadOnlyCollection<string> Tags { get; } = [.. Tags];

    public bool IsEmpty => text.Length == 0 && People.Count == 0 && Tags.Count == 0;

    public bool Matches(string title, FolderPath? folder, IReadOnlyList<string> people, IReadOnlyList<string> tags) =>
        (text.Length == 0 || Has(title) || (folder is not null && Has(folder.ToString())))
        && Any(People, people) && Any(Tags, tags);

    /// The folder is one of the results on its own, even with nothing in it.
    public bool Finds(FolderPath folder) => text.Length > 0 && People.Count == 0 && Tags.Count == 0 && Has(folder.ToString());

    bool Has(string where) => TranscriptSearch.Fold(where).Contains(text, StringComparison.Ordinal);

    static bool Any(IReadOnlyCollection<string> asked, IReadOnlyList<string> has) =>
        asked.Count == 0 || has.Any(h => asked.Contains(h, StringComparer.CurrentCultureIgnoreCase));
}
