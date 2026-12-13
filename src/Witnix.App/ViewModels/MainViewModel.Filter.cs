using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.App.ViewModels;

/// The magnifier: narrows what the sidebar lists by title or folder name, people and tags. It
/// reads nothing (the rows have it all), is not saved, and Ctrl+K does not know of it.
/// What it hides leaves the selection; the recording that is open stays open.
public sealed partial class MainViewModel
{
    readonly HashSet<string> chosenPeople = new(StringComparer.CurrentCultureIgnoreCase);
    readonly HashSet<string> chosenTags = new(StringComparer.CurrentCultureIgnoreCase);
    ListFilter filter = new("", [], []);

    // the folders closed while filtering; what is open without a filter is left as it was
    readonly HashSet<FolderPath> closedWhileFiltering = [];

    List<PersonFilter>? people; // null until the library is in

    /// Words of a title or of a folder's name.
    [ObservableProperty] public partial string FilterText { get; set; } = "";

    /// Narrows the people offered, not the list.
    [ObservableProperty] public partial string PersonQuery { get; set; } = "";

    public ObservableCollection<PersonFilter> PeopleShown { get; } = [];

    /// Why no one is offered; null when someone is.
    [ObservableProperty] public partial string? PeopleHint { get; set; }

    /// What is being asked, one to remove each.
    public ObservableCollection<FilterChip> FilterChips { get; } = [];

    public bool Filtering => !filter.IsEmpty;
    public int FilterCount => FilterChips.Count;
    public bool ShowingChips => ShowingList && Filtering;

    /// Filtered, and there is neither a recording nor a folder to show.
    public bool NoMatches { get; private set; }
    public bool ShowingNoMatches => ShowingList && NoMatches;

    int matches;

    /// The panel's foot: how many are listed.
    public string MatchLabel => Filtering ? ListTitle : Tr.Plural("count.recordings", Recordings.Count);

    /// "2 chosen", beside the people's heading; null with none.
    public string? PeopleChosen => chosenPeople.Count == 0 ? null : Tr.Plural("list_filter.chosen", chosenPeople.Count);

    /// The only tag filtering, as the tags under the list set it.
    public string? ActiveTag
    {
        get => chosenTags.Count == 1 ? chosenTags.First() : null;
        set
        {
            chosenTags.Clear();
            if (value is not null) chosenTags.Add(value);
            ApplyFilter();
            // chosen under the list, not typed: the one open goes along with what is shown, and
            // a batch it was part of ends with it
            // With nothing shown it stays open
            if (SelectedItem is { } open && Visible(open)) return;
            if (Recordings.FirstOrDefault(Visible) is not { } first) return;
            SelectedItem = null;
            SelectedItem = first;
        }
    }

    bool Visible(RecordingItem r) => filter.IsEmpty || filter.Matches(r.Title, r.Folder, r.Participants, r.Tags);

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnPersonQueryChanged(string value) => ShowPeople();

    void ApplyFilter()
    {
        filter = new(FilterText, chosenPeople, chosenTags);
        closedWhileFiltering.Clear();
        foreach (var t in TagFilters) t.IsActive = chosenTags.Contains(t.Name);
        foreach (var p in people ?? []) p.IsChecked = chosenPeople.Contains(p.Name);
        RebuildEntries();
    }

    [RelayCommand]
    void ClearListFilter()
    {
        chosenPeople.Clear();
        chosenTags.Clear();
        if (FilterText.Length > 0) FilterText = ""; // applies it
        else ApplyFilter();
    }

    void PickTag(TagFilter tag)
    {
        if (!chosenTags.Remove(tag.Name)) chosenTags.Add(tag.Name);
        ApplyFilter();
    }

    void PickPerson(PersonFilter person)
    {
        var changed = person.IsChecked ? chosenPeople.Add(person.Name) : chosenPeople.Remove(person.Name);
        if (changed) ApplyFilter();
    }

    /// Everyone named in the library and in how many recordings; the first spelling seen wins.
    void RebuildPeople()
    {
        // newest first: a person has the color of the latest recording they are in
        var counts = Recordings.SelectMany(r => r.Voices.DistinctBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase))
            .GroupBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Name: g.First().Name, Count: g.Count(), g.First().Color))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        // one no longer there cannot be asked for: it would hide everything with nothing to uncheck
        if (chosenPeople.RemoveWhere(n => !counts.Any(p => SameTag(p.Name, n))) > 0) filter = new(FilterText, chosenPeople, chosenTags);
        if (people is not null && counts.SequenceEqual(people.Select(p => (p.Name, p.Count, p.Color)))) return;
        people = counts.Select(p => new PersonFilter(p.Name, p.Count, p.Color, chosenPeople.Contains(p.Name), PickPerson)).ToList();
        ShowPeople();
    }

    void ShowPeople()
    {
        var query = TranscriptSearch.Fold(PersonQuery.Trim());
        if (people is null) return;
        var wanted = people.Where(p => TranscriptSearch.Fold(p.Name).Contains(query, StringComparison.Ordinal)).ToList();
        PeopleShown.Clear();
        foreach (var p in wanted) PeopleShown.Add(p);
        PeopleHint = wanted.Count > 0 ? null : Tr.Get(people.Count == 0 ? "list_filter.people.none" : "list_filter.people.not_found");
    }

    /// The chips, the count and the empty state, after the rows were made.
    void ShowFilterState()
    {
        var chips = new List<(string Label, Action Remove)>();
        if (FilterText.Trim() is { Length: > 0 } text) chips.Add(($"“{text}”", () => FilterText = ""));
        foreach (var name in chosenPeople.Order(StringComparer.CurrentCulture))
            chips.Add((name, () =>
            {
                chosenPeople.Remove(name);
                ApplyFilter();
            }));
        foreach (var tag in chosenTags.Order(StringComparer.CurrentCulture))
            chips.Add(("#" + tag, () =>
            {
                chosenTags.Remove(tag);
                ApplyFilter();
            }));
        // the same chips stay: the focus may be on one
        if (!chips.Select(c => c.Label).SequenceEqual(FilterChips.Select(c => c.Label)))
        {
            FilterChips.Clear();
            foreach (var (label, remove) in chips) FilterChips.Add(new FilterChip(label, remove));
        }

        matches = Filtering ? Recordings.Count(Visible) : Recordings.Count;
        NoMatches = Filtering && Recordings.Count > 0 && matches == 0 && (!FoldersView || TreeRows.Count == 0);
        foreach (var name in (string[])[nameof(Filtering), nameof(FilterCount), nameof(ShowingAll), nameof(ListTitle), nameof(NoMatches),
                     nameof(ShowingNoMatches), nameof(ShowingChips), nameof(ShowingPanes), nameof(ShowingListTitle), nameof(ShowingTitleRow),
                     nameof(MatchLabel), nameof(PeopleChosen)])
            OnPropertyChanged(name);
    }
}

/// A person in the filter's panel, with how many recordings have them.
public sealed partial class PersonFilter(string name, int count, int color, bool isChecked, Action<PersonFilter> changed) : ObservableObject
{
    public string Name { get; } = name;
    public int Count { get; } = count;

    /// Their number in the voices' colors, as in the rows and on the recording's page.
    public int Color { get; } = color;
    public string Initials => SpeakerViewModel.InitialsOf(Name);
    public IBrush AvatarColor => Color < 0 ? Themes.Brush("SpeakerSoftUnknown") : Themes.SpeakerAvatarBrush(Color);
    public IBrush InkColor => Color < 0 ? Themes.Brush("SpeakerUnknown") : Themes.SpeakerBrush(Color);

    [ObservableProperty] public partial bool IsChecked { get; set; } = isChecked;

    partial void OnIsCheckedChanged(bool value) => changed(this);
}

/// One thing the list is filtered by.
public sealed partial class FilterChip(string label, Action remove) : ObservableObject
{
    public string Label { get; } = label;

    [RelayCommand]
    void Remove() => remove();
}
