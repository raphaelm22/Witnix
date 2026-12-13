using Witnix.Core.Search;

namespace Witnix.App.ViewModels;

public enum SearchKind { Speech, Note, Tag }

/// One thing found in a meeting: a sentence, a line of the notes or a tag.
public sealed record SearchResult(string Directory, SearchKind Kind, int SegmentIndex, string Where, IReadOnlyList<TextPart> Parts);

/// A meeting of the search results: its title, where and when it was, and what was found in it.
public sealed record SearchGroup(string Directory, string RecordingTitle, IReadOnlyList<TextPart> TitleParts, string Meta,
    IReadOnlyList<SearchResult> Hits);
