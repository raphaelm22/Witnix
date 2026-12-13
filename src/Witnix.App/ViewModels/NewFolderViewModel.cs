using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// "New folder": the name, by the rules "Move to…" has, and why it could not be made.
public sealed partial class NewFolderViewModel(Func<FolderPath, Task> create) : ObservableObject
{
    bool creating;

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool CanCreate { get; set; }

    partial void OnNameChanged(string value)
    {
        CanCreate = FolderPath.TryCreate(value ?? "") is not null;
        Error = CanCreate || string.IsNullOrWhiteSpace(value) ? null : Tr.Get("folder.invalid");
    }

    /// True when it was made; otherwise what was typed stays, with what went wrong.
    public async Task<bool> CreateAsync()
    {
        if (creating || FolderPath.TryCreate(Name ?? "") is not { } folder) return false;
        creating = true;
        try
        {
            await create(folder);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.folder", e.Message);
            return false;
        }
        finally
        {
            creating = false;
        }
    }
}
