using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.App.ViewModels;

/// Ctrl+K: looks into every recording's title, speech, notes and tags, as the words are typed.
/// The speech is searched by the Host; the rest is what the list has, and the notes files.
/// Smart search embeds the query, so it waits for Enter.
public sealed partial class MainViewModel
{
    // of a meeting's sentences, so that the next meeting stays in sight
    const int SpeechHits = 3;

    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial bool SemanticSearch { get; set; }
    [ObservableProperty] public partial bool Searching { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowingList), nameof(ShowingTimeline), nameof(ShowingPanes), nameof(ShowingListTitle), nameof(ShowingTitleRow),
        nameof(ShowingChips), nameof(ShowingNoMatches))]
    public partial bool ShowingResults { get; set; }

    public bool ShowingList => !ShowingResults;
    [ObservableProperty] public partial string SearchStatus { get; set; } = "";

    /// What could not be looked into: not read is not the same as not there.
    [ObservableProperty] public partial string SearchNotice { get; set; } = "";

    [ObservableProperty] public partial bool NothingFound { get; set; }
    [ObservableProperty] public partial string NothingFoundTitle { get; set; } = "";

    public ObservableCollection<SearchGroup> SearchResults { get; } = [];

    /// A folder was open when the search began: the results can be kept to it.
    [ObservableProperty] public partial bool HasScope { get; set; }
    [ObservableProperty] public partial string ScopeText { get; set; } = "";
    [ObservableProperty] public partial bool ScopeOnly { get; set; }

    FolderPath? scope;
    string asked = "";
    List<(FolderPath? Folder, SearchGroup Group)> found = [];
    int searches;
    CancellationTokenSource? searching, typing;

    /// How long the typing has to stop before a search; tests shorten it.
    internal TimeSpan TypingDelay = TimeSpan.FromMilliseconds(250);

    partial void OnSearchTextChanged(string value)
    {
        typing?.Cancel();
        if (value.Trim().Length == 0) HideResults(); // what was typed stays
        else if (!SemanticSearch) _ = SearchSoonAsync((typing = new()).Token);
    }

    async Task SearchSoonAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TypingDelay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await SearchAsync();
    }

    partial void OnSemanticSearchChanged(bool value)
    {
        if (ShowingResults) _ = SearchAsync();
    }

    partial void OnScopeOnlyChanged(bool value)
    {
        if (ShowingResults) ShowFound();
    }

    [RelayCommand]
    async Task SearchAsync()
    {
        typing?.Cancel();
        var q = SearchText.Trim();
        if (q.Length == 0)
        {
            HideResults();
            return;
        }
        var search = ++searches;
        searching?.Cancel();
        var ct = (searching = new()).Token;
        if (!ShowingResults) KeepScope();
        var semantic = SemanticSearch;
        Searching = true;
        NothingFound = false;
        SearchStatus = Tr.Get(semantic ? "search.searching_meaning" : "search.searching");
        EndBatch();
        ShowingResults = true;
        _ = SetSidebarCollapsedAsync(false); // the results are listed there
        try
        {
            var speech = host.SearchAsync(q, semantic, ct);
            await loading; // titles, tags and folders come from the list
            var items = Recordings.ToList();
            var directories = items.Select(r => (r.Directory, r.HasTranscript)).ToList();
            var disk = Task.Run(() => ReadNotes(directories, q, ct), ct);
            var hits = await speech;
            var (notes, unread) = await disk;
            if (search != searches) return; // a newer search has the screen
            asked = q;
            found = Group(items, q, semantic, hits, notes);
            SearchNotice = unread == 0 ? "" : Tr.Plural("search.unread", unread);
            ShowFound();
        }
        catch (Exception e)
        {
            if (search != searches) return;
            found = [];
            SearchResults.Clear();
            SearchNotice = "";
            SearchStatus = Tr.Format("search.failed", e.Message);
        }
        finally
        {
            if (search == searches) Searching = false;
        }
    }

    void KeepScope()
    {
        scope = SelectedItem?.Folder;
        ScopeOnly = false;
        HasScope = scope is not null;
        ScopeText = scope is null ? "" : Tr.Format("search.only_in", scope.Name);
    }

    /// The lines of the notes that have the query, and how many recordings have a file that
    /// could not be opened. One try each: a held file is said, not waited for.
    static (Dictionary<string, string> Notes, int Unread) ReadNotes(IEnumerable<(string Directory, bool HasTranscript)> recordings, string query, CancellationToken ct)
    {
        var folded = TranscriptSearch.Fold(query);
        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unread = 0;
        foreach (var (directory, hasTranscript) in recordings)
        {
            ct.ThrowIfCancellationRequested();
            var rec = new RecordingFolder(directory);
            var failed = false;
            try
            {
                var path = rec.PathOf(RecordingFolder.NotesFile);
                if (File.Exists(path) && File.ReadLines(path).FirstOrDefault(l => TranscriptSearch.Fold(l).Contains(folded, StringComparison.Ordinal)) is { } line)
                    notes[directory] = line;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                failed = true;
            }
            // the Host passes over a transcript it cannot open: it is noticed here
            if (hasTranscript && rec.ReadTranscript() is null) failed = true;
            if (failed) unread++;
        }
        return (notes, unread);
    }

    /// Meetings with the query in their title first; then, by date or, by meaning, by score.
    List<(FolderPath?, SearchGroup)> Group(IReadOnlyList<RecordingItem> items, string query, bool semantic,
        IReadOnlyList<SearchHit> hits, Dictionary<string, string> notes)
    {
        var speech = hits.ToLookup(h => h.RecordingDirectory, StringComparer.OrdinalIgnoreCase);
        var tag = TranscriptSearch.Fold(query.TrimStart('#'));
        var groups = new List<(bool Titled, double Score, FolderPath? Folder, SearchGroup Group)>();
        foreach (var item in items) // newest first
        {
            var name = item.Data?.Metadata?.Name ?? item.MeetingName;
            var titled = name is not null && TranscriptSearch.Highlight(name, query).Any(p => p.Hit);
            var said = speech[item.Directory];
            var best = said.Select(h => h.Score).DefaultIfEmpty(0).Max();
            var results = (semantic ? said.OrderByDescending(h => h.Score) : said.OrderBy(h => h.SegmentIndex))
                .Take(SpeechHits)
                .Select(h => new SearchResult(item.Directory, SearchKind.Speech, h.SegmentIndex, SegmentViewModel.Format(h.Start),
                    TranscriptSearch.Snippet(h.Text, query)))
                .ToList();
            if (notes.TryGetValue(item.Directory, out var line))
                results.Add(new SearchResult(item.Directory, SearchKind.Note, -1, Tr.Get("search.where.note"), TranscriptSearch.Snippet(line, query)));
            if (tag.Length > 0)
                foreach (var t in item.Tags.Where(t => TranscriptSearch.Fold(t).Contains(tag, StringComparison.Ordinal)))
                    results.Add(new SearchResult(item.Directory, SearchKind.Tag, -1, Tr.Get("search.where.tag"),
                        [new TextPart("#", false), .. TranscriptSearch.Highlight(t, query.TrimStart('#'))]));
            if (!titled && results.Count == 0) continue;
            var meta = string.Join(" · ", new[]
            {
                item.FolderText,
                item.StartedAt.ToString(Tr.Get(item.StartedAt.Year == DateTime.Today.Year ? "row.date_format" : "search.date_format"), Tr.Culture),
                item.DurationSeconds > 0 ? RecordingItem.FormatDuration(item.DurationSeconds) : "",
            }.Where(p => p.Length > 0));
            groups.Add((titled, best, item.Folder,
                new SearchGroup(item.Directory, item.FullTitle, TranscriptSearch.Highlight(item.FullTitle, query), meta, results)));
        }
        return groups.OrderByDescending(g => g.Titled).ThenByDescending(g => semantic ? g.Score : 0)
            .Select(g => (g.Folder, g.Group)).ToList();
    }

    void ShowFound()
    {
        SearchResults.Clear();
        foreach (var (folder, group) in found)
            if (!ScopeOnly || Within(folder, scope!))
                SearchResults.Add(group);
        var count = SearchResults.Count;
        NothingFound = count == 0;
        NothingFoundTitle = Tr.Format("search.none.title", asked);
        SearchStatus = Tr.Plural("search.results", count);
    }

    static bool Within(FolderPath? folder, FolderPath parent) =>
        folder is not null && folder.Segments.Take(parent.Segments.Count).SequenceEqual(parent.Segments, StringComparer.OrdinalIgnoreCase);

    [RelayCommand]
    void ClearSearch()
    {
        SearchText = "";
        HideResults();
    }

    void HideResults()
    {
        searches++;
        searching?.Cancel();
        found = [];
        SearchResults.Clear();
        SearchStatus = SearchNotice = "";
        Searching = NothingFound = false;
        ShowingResults = false;
    }

    /// A meeting of the results: opens it, at the first thing found in it.
    public SegmentViewModel? Open(SearchGroup group)
    {
        if (group.Hits.Count > 0) return Open(group.Hits[0]);
        Show(group.Directory);
        return null;
    }

    /// Opens the recording of a result: at its notes, or returning the sentence to be shown.
    public SegmentViewModel? Open(SearchResult result)
    {
        if (Show(result.Directory) is not { } recording) return null;
        if (result.Kind == SearchKind.Note) recording.ShowNotesTabCommand.Execute(null);
        return result.Kind == SearchKind.Speech ? recording.Segments.ElementAtOrDefault(result.SegmentIndex) : null;
    }

    RecordingViewModel? Show(string directory)
    {
        if (Find(directory) is not { } item) return null; // deleted since the search
        if (!Visible(item)) ClearListFilter();
        SelectedItem = item;
        Reveal();
        return Selected;
    }
}
