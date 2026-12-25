using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// "Add a tag to N recordings": which ones, a box to type it and the tags there are. Its result
/// is the tag, or null when it was left.
public sealed class TagWindow : Window
{
    public TagWindow(IReadOnlyList<RecordingItem> items, IReadOnlyList<string> known)
    {
        var title = Tr.Plural("batch.tag.title", items.Count);
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var box = new TextBox { Name = "TagName", PlaceholderText = Tr.Get("batch.tag.name") };
        var add = new Button { Name = "TagAdd", Content = Tr.Get("batch.tag.add"), Classes = { "primary" }, IsEnabled = false };
        var no = new Button { Content = Tr.Get("common.cancel"), Classes = { "subtle" } };
        box.TextChanged += (_, _) => add.IsEnabled = !string.IsNullOrWhiteSpace(box.Text?.Replace("#", ""));
        add.Click += (_, _) => Close(box.Text);
        no.Click += (_, _) => Close(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
            else if (e.Key == Key.Enter && e.Source is TextBox && add.IsEnabled) Close(box.Text);
        };
        Opened += (_, _) => box.Focus();

        var tags = new WrapPanel();
        foreach (var name in known)
        {
            var tag = new Button { Content = "#" + name, Classes = { "tag" }, Margin = new Thickness(0, 0, 6, 6) };
            tag.Click += (_, _) => Close(name);
            tags.Children.Add(tag);
        }

        Content = new StackPanel
        {
            [Motion.ArriveProperty] = Entrance.Rise,
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = MainViewModel.Listed(items), Classes = { "muted" }, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
                box,
                new ScrollViewer { Content = tags, MaxHeight = 160 },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { no, add } },
            },
        };
    }
}
