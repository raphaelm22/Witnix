using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// A recording as Settings > Storage lists it. Busy: being recorded, queued or transcribed.
public sealed record StorageRecording(RecordingUse Use, string Title, bool Busy);

/// Settings > Storage: what each meeting takes on disk, and deleting its audio or all of it.
/// Nothing goes without the user choosing it and saying yes.
public sealed partial class StorageViewModel : ObservableObject
{
    readonly ISettingsStore? store;
    bool loading;

    public StorageViewModel(ISettingsStore? store)
    {
        this.store = store;
        Sorts = [new(Tr.Get("storage.sort.largest"), false), new(Tr.Get("storage.sort.oldest"), true)];
        Sort = Sorts[0];
    }

    /// The view's yes/no question: title, message, what the yes button says.
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    public ObservableCollection<StorageRow> Rows { get; } = [];
    public IReadOnlyList<Choice<bool>> Sorts { get; }

    [ObservableProperty] public partial Choice<bool> Sort { get; set; }
    [ObservableProperty] public partial string TotalText { get; private set; } = "";
    [ObservableProperty] public partial string SelectionText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    IReadOnlyList<StorageRow> Selected => Rows.Where(r => r.IsSelected).ToList();

    partial void OnSortChanged(Choice<bool> value) => Show(Rows.ToList());

    /// Reads the library again; what was selected stays selected.
    public async Task LoadAsync()
    {
        if (store is null || loading) return;
        loading = true;
        try
        {
            var chosen = Selected.Select(r => r.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var now = DateTime.Now;
            var rows = (await store.ListStorageAsync()).Select(r => new StorageRow(r, now)).ToList();
            foreach (var row in rows)
            {
                row.IsSelected = chosen.Contains(row.Directory);
                row.PropertyChanged += OnRowChanged;
            }
            TotalText = Tr.Format("storage.total", Size(rows.Sum(r => r.Use.Bytes)), Size(rows.Sum(r => r.Use.AudioBytes)));
            Show(rows);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = e.Message;
        }
        finally
        {
            loading = false;
        }
    }

    void Show(IReadOnlyList<StorageRow> rows)
    {
        var sorted = Sort.Value ? rows.OrderBy(r => r.Use.Started) : rows.OrderByDescending(r => r.Use.Bytes);
        var list = sorted.ToList();
        Rows.Clear();
        foreach (var row in list) Rows.Add(row);
        ShowSelection();
    }

    void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StorageRow.IsSelected)) ShowSelection();
    }

    void ShowSelection()
    {
        var chosen = Selected;
        SelectionText = chosen.Count == 0 ? Tr.Get("storage.selection.none")
            : Tr.Format("storage.selection", chosen.Count, Size(chosen.Sum(r => r.Use.AudioBytes)), Size(chosen.Sum(r => r.Use.Bytes)));
        DeleteAudioCommand.NotifyCanExecuteChanged();
        DeleteMeetingsCommand.NotifyCanExecuteChanged();
    }

    static string Size(long bytes) => SetupViewModel.FormatSize(bytes);

    [RelayCommand]
    void SelectRecommended()
    {
        foreach (var row in Rows) row.IsSelected = row.Recommended;
    }

    bool CanDeleteAudio => Selected.Any(r => r.Use.AudioBytes > 0);
    bool CanDeleteMeetings => Selected.Count > 0;

    [RelayCommand(CanExecute = nameof(CanDeleteAudio))]
    Task DeleteAudioAsync() => DeleteAsync(Selected.Where(r => r.Use.AudioBytes > 0).ToList(), audioOnly: true);

    [RelayCommand(CanExecute = nameof(CanDeleteMeetings))]
    Task DeleteMeetingsAsync() => DeleteAsync(Selected, audioOnly: false);

    async Task DeleteAsync(IReadOnlyList<StorageRow> rows, bool audioOnly)
    {
        if (store is null || Confirm is null || rows.Count == 0) return;
        var size = Size(rows.Sum(r => audioOnly ? r.Use.AudioBytes : r.Use.Bytes));
        var kind = audioOnly ? "audio" : "meeting";
        var message = Tr.Format($"storage.confirm.{kind}", rows.Count, size);
        if (rows.Count(r => !r.Use.Transcribed) is > 0 and var untranscribed)
            message += "\n\n" + Tr.Format("storage.confirm.untranscribed", untranscribed);
        if (!await Confirm(Tr.Get($"storage.confirm.{kind}.title"), message + "\n\n" + Listed(rows), Tr.Get("delete.confirm"))) return;

        Error = "";
        try
        {
            var result = await store.DeleteStorageAsync(rows.Select(r => r.Directory).ToList(), audioOnly, forGood: false);
            var errors = result.Errors.ToList();
            var left = rows.Where(r => result.NeedsConfirmation.Contains(r.Directory, StringComparer.OrdinalIgnoreCase)).ToList();
            if (left.Count > 0 && await Confirm(Tr.Get("delete.permanent.title"),
                    Tr.Format($"storage.permanent.{kind}", left.Count) + "\n\n" + Listed(left), Tr.Get("delete.permanent.confirm")))
                errors.AddRange((await store.DeleteStorageAsync(left.Select(r => r.Directory).ToList(), audioOnly, forGood: true)).Errors);
            if (errors.Count > 0) Error = Tr.Format("error.delete", string.Join("; ", errors));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.delete", e.Message);
        }
        await LoadAsync(); // whatever happened, the list shows what is on disk
    }

    static string Listed(IReadOnlyList<StorageRow> rows) =>
        string.Join("\n", rows.Take(8).Select(r => "• " + r.Title)) + (rows.Count > 8 ? "\n…" : "");
}

/// One meeting of the list.
public sealed partial class StorageRow(StorageRecording recording, DateTime now) : ObservableObject
{
    public RecordingUse Use => recording.Use;
    public string Directory => recording.Use.Directory;
    public string Title => recording.Title;
    public string DateText => recording.Use.Started.ToString("d", Tr.Culture);
    public string SizeText => SetupViewModel.FormatSize(recording.Use.Bytes);
    public bool CanSelect => !recording.Busy && !recording.Use.Open;
    public bool Recommended => CanSelect && recording.Use.Recommended(now);

    public bool IsSelected
    {
        get;
        set => SetProperty(ref field, value && CanSelect);
    }
}
