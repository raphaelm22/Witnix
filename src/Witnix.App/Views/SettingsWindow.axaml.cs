using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Witnix.App.Localization;
using Witnix.App.Theming;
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
            else if (e.PropertyName == nameof(SettingsViewModel.AdvancedOpen)) ShowAdvanced();
        };
        Opened += (_, _) =>
        {
            ShowPages();
            SearchBox.Focus();
        };
        Closing += async (_, _) => await vm.FlushAsync();
        // what a screen reader says of a theme: its card has no text of its own as content
        ThemeList.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, vm.Themes[e.Index].Label + ", " + vm.Themes[e.Index].About);
        // little room: a wide control goes under its text
        PageList.SizeChanged += (_, e) => PageList.Classes.Set("narrow", e.NewSize.Width < 600);
    }

    IEnumerable<StackPanel> PageSections =>
        PageList.Children.OfType<StackPanel>().Where(p => p.Classes.Contains("page"));

    /// The category's page; while searching, the settings that match, on every page.
    void ShowPages()
    {
        if (Vm is not { } vm) return;
        var query = TranscriptSearch.Fold(vm.Search.Trim());
        // storage is a page of its own, where only the list scrolls; a search finds the way to it
        var storage = query.Length == 0 && vm.Category.Key == "storage";
        Show(StoragePage, storage, animate: true);
        Pages.IsVisible = !storage;
        if (storage) _ = vm.OpenedAsync("storage");
        var any = storage;
        foreach (var page in PageSections)
        {
            var key = page.Tag as string ?? "";
            var shown = false;
            foreach (var group in page.Children.OfType<StackPanel>()) group.IsVisible = false;
            var settings = page.GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("setting")).ToList();
            var folded = Folded(vm, query, settings);
            foreach (var setting in settings)
            {
                // "unavailable": not on this system or build. A class, as IsVisible is written here
                setting.IsVisible = !setting.Classes.Contains("unavailable")
                    && (folded.TryGetValue(setting, out var open) ? open : query.Length == 0 || Matches(setting, query));
                shown |= setting.IsVisible;
                // a line of a panel: the group shows with its first one, which has no rule over it
                if (setting.GetLogicalAncestors().OfType<StackPanel>().FirstOrDefault(p => p.Classes.Contains("group")) is not { } its) continue;
                setting.Classes.Set("first", setting.IsVisible && !its.IsVisible);
                its.IsVisible |= setting.IsVisible;
            }
            Show(page, query.Length == 0 ? key == vm.Category.Key && !storage : shown, animate: query.Length == 0);
            any |= page.IsVisible;
            if (page.IsVisible && key != "storage") _ = vm.OpenedAsync(key);
        }
        NothingFound.IsVisible = !any;
        Pages.ScrollToHome();

        // a page comes in from its title down as its category is chosen; not at every letter of a search
        static void Show(Control page, bool on, bool animate)
        {
            if (page.IsVisible == on) return;
            page.IsVisible = on;
            if (on && animate) Motion.Cascade(page);
        }
    }

    static bool Matches(Control setting, string query) => TranscriptSearch.Fold(TextOf(setting)).Contains(query, StringComparison.Ordinal);

    /// What "Avançado" holds and its own line, each shown or not: folded away unless opened; while
    /// searching, what is found in it, under its line. Where there is no quality to choose
    /// (macOS) nothing is folded, and these settings are like any other.
    Dictionary<Border, bool> Folded(SettingsViewModel vm, string query, List<Border> settings)
    {
        var shown = new Dictionary<Border, bool>();
        if (!vm.HasQuality || !settings.Contains(AdvancedLine)) return shown;
        var inside = settings.Where(s => s.Classes.Contains("advanced")).ToList();
        var whole = query.Length > 0 && Matches(AdvancedLine, query);
        foreach (var setting in inside)
            shown[setting] = query.Length == 0 ? vm.AdvancedOpen : whole || Matches(setting, query);
        shown[AdvancedLine] = query.Length == 0 || whole || shown.ContainsValue(true);
        ShowFold(inside.Any(s => shown[s]));
        return shown;
    }

    void ShowAdvanced()
    {
        if (Vm is not { HasQuality: true } vm || vm.Search.Trim().Length > 0) return;
        ModelSetting.IsVisible = DeviceSetting.IsVisible = vm.AdvancedOpen;
        ShowFold(vm.AdvancedOpen);
    }

    void ShowFold(bool open)
    {
        AdvancedButton.IsOpen = open;
        AdvancedButton.Classes.Set("collapsed", !open);
    }

    void OnOpenStorage(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.Category = vm.Categories.Single(c => c.Key == "storage");
        vm.Search = "";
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
        vm.Mcp.Copied = true;
        await Task.Delay(TimeSpan.FromSeconds(4));
        vm.Mcp.Copied = false;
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
            [Motion.ArriveProperty] = Entrance.Rise,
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
            [Motion.ArriveProperty] = Entrance.Rise,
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
