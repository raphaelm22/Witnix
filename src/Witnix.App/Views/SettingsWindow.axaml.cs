using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.Core.Search;

namespace Witnix.App.Views;

/// The settings, like VS Code's: one page per category, or, while searching, every setting whose
/// texts match on every page. Changes save as they are made; closing saves what is pending.
public sealed partial class SettingsWindow : Window
{
    public SettingsViewModel? Vm => DataContext as SettingsViewModel;

    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(SettingsViewModel vm) : this()
    {
        DataContext = vm;
#if MACOS
        MacMenu.ForWindow(this);
#endif
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.Category) or nameof(SettingsViewModel.Search)) ShowPages();
        };
        Opened += (_, _) =>
        {
            ShowPages();
            SearchBox.Focus();
        };
        Closing += async (_, _) =>
        {
            vm.Ai.CancelTest();
            await vm.FlushAsync();
        };
    }

    IEnumerable<StackPanel> PageSections =>
        PageList.Children.OfType<StackPanel>().Where(p => p.Classes.Contains("page"));

    /// The category's page; while searching, the settings that match, on every page.
    void ShowPages()
    {
        if (Vm is not { } vm) return;
        var query = TranscriptSearch.Fold(vm.Search.Trim());
        var any = false;
        foreach (var page in PageSections)
        {
            var key = page.Tag as string ?? "";
            var shown = false;
            foreach (var setting in page.Children.OfType<Border>().Where(b => b.Classes.Contains("setting")))
            {
                // "unavailable": not on this system or build. A class, as IsVisible is written here
                setting.IsVisible = !setting.Classes.Contains("unavailable")
                    && (query.Length == 0 || TranscriptSearch.Fold(TextOf(setting)).Contains(query, StringComparison.Ordinal));
                shown |= setting.IsVisible;
            }
            page.IsVisible = query.Length == 0 ? key == vm.Category.Key : shown;
            any |= page.IsVisible;
            if (page.IsVisible) _ = vm.OpenedAsync(key);
        }
        NothingFound.IsVisible = !any;
        Pages.ScrollToHome();
    }

    /// What a setting says (titles, hints, options) plus its Tag's extra words, for the search.
    internal static string TextOf(Control setting)
    {
        var parts = new List<string>();
        if (setting.Tag is string extra) parts.Add(extra);
        foreach (var c in setting.GetLogicalDescendants())
        {
            if (c is TextBlock { Text: { } t }) parts.Add(t);
            else if (c is ContentControl { Content: string s }) parts.Add(s);
        }
        return string.Join(' ', parts);
    }

    void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Vm is { Search.Length: > 0 } vm)
        {
            vm.Search = "";
            e.Handled = true;
        }
    }

    async void OnFolderLostFocus(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.CommitFolderCommand.ExecuteAsync(null);
    }

    async void OnFolderKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Vm is { } vm) await vm.CommitFolderCommand.ExecuteAsync(null);
    }

    async void OnBrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var start = Directory.Exists(vm.RecordingsFolder) ? await StorageProvider.TryGetFolderFromPathAsync(vm.RecordingsFolder) : null;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Tr.Get("settings.folder.title"), SuggestedStartLocation = start });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
        vm.RecordingsFolder = path;
        await vm.CommitFolderCommand.ExecuteAsync(null);
    }

    async void OnTokenKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Vm is { } vm) await vm.SaveTokenCommand.ExecuteAsync(null);
    }

    /// The links of the token's step by step open in the browser.
    async void OnOpenLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string url }) await Launcher.LaunchUriAsync(new Uri(url));
    }

    async void OnCopyMcpConfig(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(vm.Mcp.GenericConfig);
        vm.Mcp.Message = Tr.Get("mcp.copied");
    }
}

/// A yes/no question inside the app (no system dialogs).
public sealed class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string message, string confirm)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var yes = new Button { Content = confirm, Classes = { "primary" } };
        var no = new Button { Content = Tr.Get("common.cancel"), Classes = { "subtle" } };
        yes.Click += (_, _) => Close(true);
        no.Click += (_, _) => Close(false);
        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = title, FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } },
            },
        };
    }
}

/// A question with two answers and a way out: true for the first, false for the other, null
/// when closed.
public sealed class ChoiceWindow : Window
{
    public ChoiceWindow(string title, string message, string yes, string no)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var first = new Button { Content = yes, Classes = { "primary" } };
        var other = new Button { Content = no, Classes = { "subtle" } };
        first.Click += (_, _) => Close(true);
        other.Click += (_, _) => Close(false);
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) Close(null);
        };
        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = title, FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Children = { other, first } },
            },
        };
    }
}
