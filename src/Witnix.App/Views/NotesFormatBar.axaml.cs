using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mavalonia.Markdown.Rendering.Texts;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

/// The formatting bar over the notes: a row of buttons that never takes the focus or the
/// selection from the text, shows what is selected as it is, and moves what does not fit into
/// its "more" menu. Its keys work with the caret in the text. One stop for Tab: the arrows go
/// along it, Escape goes back to the text.
public sealed partial class NotesFormatBar : UserControl
{
    /// A button of the bar, and its row in the "more" menu. The lower the Drop, the sooner it goes
    /// there; without one it stays.
    sealed record Tool(string Name, string Text, string Icon, KeyGesture? Key, Action<NotesEditor> Run, Func<Now, bool>? IsOn = null, Func<Now, bool>? Can = null, int? Drop = null)
    {
        public Button Button = null!;
        public MenuItem Item = null!;
    }

    /// What the bar shows of the text.
    readonly record struct Now(NotesEditor Editor, NotesFormatState State)
    {
        // a title is bold already
        public bool InTitles => State.CanFormat && State.Style is NoteStyle.Title or NoteStyle.Subtitle;
        public bool CanFormat => State.CanFormat;
    }

    const double ToolWidth = 28, StyleWidth = 88, DividerWidth = 11;

    readonly List<Tool> tools;
    readonly List<(NoteStyle Style, KeyGesture? Key, MenuItem Item)> styles;
    readonly Button more;
    internal readonly MenuFlyout styleMenu, moreMenu;
    internal readonly Flyout linkBox;
    readonly TextBox linkText, linkAddress;
    readonly TextBlock linkError;
    readonly Button linkRemove;
    bool refreshing;

    static KeyGesture Shift(Key key) => new(key, Shortcuts.Command | KeyModifiers.Shift);

    public NotesFormatBar()
    {
        InitializeComponent();
        tools =
        [
            new("NotesBold", "bold", "bold", new(Key.B, Shortcuts.Command), e => e.Toggle(TextFormats.Bold), n => !n.InTitles && n.Editor.Has(TextFormats.Bold), n => !n.InTitles),
            new("NotesItalic", "italic", "italic", new(Key.I, Shortcuts.Command), e => e.Toggle(TextFormats.Italic), n => n.Editor.Has(TextFormats.Italic), Drop: 8),
            new("NotesStrike", "strikethrough", "strikethrough", Shift(Key.X), e => e.Toggle(TextFormats.Strikethrough), n => n.Editor.Has(TextFormats.Strikethrough), Drop: 4),
            new("NotesCode", "code", "code", null, e => e.Toggle(TextFormats.Code), n => n.Editor.Has(TextFormats.Code), Drop: 2),
            new("NotesList", "list", "list", Shift(Key.D8), e => e.ToggleList(NoteList.Bullets), n => n.State.Bullets, n => n.CanFormat),
            new("NotesNumbered", "numbered", "list-numbered", Shift(Key.D7), e => e.ToggleList(NoteList.Numbers), n => n.State.Numbers, n => n.CanFormat, 6),
            new("NotesTasks", "tasks", "tasks", Shift(Key.D9), e => e.ToggleList(NoteList.Tasks), n => n.State.Tasks, n => n.CanFormat),
            new("NotesQuote", "quote", "quote", null, e => e.ToggleQuote(), n => n.State.Quote, n => n.CanFormat, 3),
            new("NotesLink", "link", "link", Shift(Key.K), AskForTheLink, n => n.Editor.InALink, n => n.CanFormat && n.Editor.LinkToEdit() is not null, 5),
            new("NotesInsertTime", "time", "time-insert", Shift(Key.H), _ => InsertTime?.Invoke(this, EventArgs.Empty), Drop: 7),
            new("NotesRule", "rule", "rule", null, e => e.InsertRule(), Drop: 1),
        ];

        styles =
        [
            (NoteStyle.Text, null, MakeStyle(NoteStyle.Text, null)),
            (NoteStyle.Title, Shift(Key.D1), MakeStyle(NoteStyle.Title, Shift(Key.D1))),
            (NoteStyle.Subtitle, Shift(Key.D2), MakeStyle(NoteStyle.Subtitle, Shift(Key.D2))),
        ];
        styleMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var (_, _, item) in styles) styleMenu.Items.Add(item);
        NotesStyle.Click += (_, _) => Open(styleMenu, NotesStyle);

        moreMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var tool in tools)
        {
            if (tool.Name is "NotesBold" or "NotesList" or "NotesLink") Bar.Children.Add(new Border { Classes = { "divider" } });
            Bar.Children.Add(tool.Button = MakeButton(tool));
            moreMenu.Items.Add(tool.Item = MakeItem(tool));
        }
        more = new Button { Name = "NotesFormatMore", Classes = { "tool" }, Content = new IconView { FillData = Icon("more.Fill") } };
        ToolTip.SetTip(more, Tr.Get("notes.format.more"));
        AutomationProperties.SetName(more, Tr.Get("notes.format.more"));
        more.Click += (_, _) => Open(moreMenu, more);
        Bar.Children.Add(more);

        // ---- the link's box ----
        linkText = new TextBox { Name = "NotesLinkText", MinWidth = 240 };
        linkAddress = new TextBox { Name = "NotesLinkAddress", MinWidth = 240 };
        linkError = new TextBlock { Text = Tr.Get("notes.link.invalid"), Classes = { "error" }, FontSize = 12, IsVisible = false };
        AutomationProperties.SetLiveSetting(linkError, AutomationLiveSetting.Assertive);
        AutomationProperties.SetName(linkText, Tr.Get("notes.link.text"));
        AutomationProperties.SetName(linkAddress, Tr.Get("notes.link.address"));
        linkRemove = new Button { Name = "NotesLinkRemove", Classes = { "ghost" }, Content = Tr.Get("notes.link.remove") };
        var cancel = new Button { Classes = { "ghost" }, Content = Tr.Get("common.cancel") };
        var apply = new Button { Name = "NotesLinkApply", Classes = { "primary" }, Content = Tr.Get("notes.link.apply"), IsDefault = true };
        linkAddress.TextChanged += (_, _) => linkError.IsVisible = false;
        cancel.Click += (_, _) => linkBox!.Hide();
        apply.Click += (_, _) => ApplyTheLink();
        linkRemove.Click += (_, _) =>
        {
            linkBox!.Hide();
            if (link is { } old) Editor?.RemoveLink(old);
        };
        linkBox = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = Tr.Get("notes.link.text"), Classes = { "muted" }, FontSize = 12 }, linkText,
                    new TextBlock { Text = Tr.Get("notes.link.address"), Classes = { "muted" }, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) }, linkAddress, linkError,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { linkRemove, cancel, apply } },
                },
            },
        };
        foreach (FlyoutBase flyout in new FlyoutBase[] { styleMenu, moreMenu, linkBox }) flyout.Closed += (_, _) => Closed(flyout);

        AddHandler(PointerPressedEvent, LeaveTheFocus, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, e) => KeyboardNavigation.SetTabOnceActiveElement(Bar, e.Source as IInputElement));
        KeyboardNavigation.SetTabNavigation(Bar, KeyboardNavigationMode.Once);
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        Refresh();
    }

    static Geometry? Icon(string name) => Application.Current?.FindResource("Icon." + name) as Geometry;

    static string TextOf(Tool tool) => Tr.Get(tool.Text == "time" ? "notes.insert_time" : "notes.format." + tool.Text);

    Button MakeButton(Tool tool)
    {
        var button = tool.IsOn is null || tool.Text == "link" ? new Button() : new ToggleButton();
        button.Name = tool.Name;
        button.Classes.Add("tool");
        button.Content = new IconView { Data = Icon(tool.Icon) };
        var text = tool.Text == "time" ? Tr.Get("notes.insert_time.tip") : TextOf(tool);
        ToolTip.SetTip(button, tool.Key is { } key ? $"{text} ({key.ToString("p", null)})" : text);
        AutomationProperties.SetName(button, TextOf(tool));
        if (tool.Key is { } shortcut) AutomationProperties.SetAcceleratorKey(button, shortcut.ToString("p", null));
        button.Click += (_, _) => Run(tool);
        return button;
    }

    MenuItem MakeItem(Tool tool)
    {
        var item = new MenuItem { Header = TextOf(tool), InputGesture = tool.Key, Icon = new IconView { Data = Icon(tool.Icon) }, IsVisible = false };
        item.Click += (_, _) => Dispatcher.UIThread.Post(() => Run(tool)); // once the menu is closed: the link has a box of its own
        return item;
    }

    MenuItem MakeStyle(NoteStyle style, KeyGesture? key)
    {
        var item = new MenuItem { Header = NameOf(style), InputGesture = key, ToggleType = MenuItemToggleType.Radio };
        item.Click += (_, _) =>
        {
            if (Ready() is { } editor) editor.SetStyle(style);
        };
        return item;
    }

    static string NameOf(NoteStyle? style) => Tr.Get("notes.format." + style switch { NoteStyle.Text => "text", NoteStyle.Title => "title", NoteStyle.Subtitle => "subtitle", _ => "mixed" });

    /// The time is the window's to know: where the recording or the player is.
    public event EventHandler? InsertTime;

    public static readonly StyledProperty<NotesEditor?> EditorProperty = AvaloniaProperty.Register<NotesFormatBar, NotesEditor?>(nameof(Editor));

    /// The notes' editor that the bar formats.
    public NotesEditor? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsKeyboardFocusWithinProperty) RefreshSoon();
        if (change.Property != EditorProperty) return;
        if (change.GetOldValue<NotesEditor?>() is { } old)
        {
            old.StateChanged -= OnStateChanged;
            old.MoveOn -= OnMoveOn;
            old.PropertyChanged -= OnEditorPropertyChanged;
            old.RemoveHandler(KeyDownEvent, OnShortcut);
        }
        if (Editor is not { } editor) return;
        editor.StateChanged += OnStateChanged;
        editor.MoveOn += OnMoveOn;
        editor.PropertyChanged += OnEditorPropertyChanged;
        editor.AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Refresh();
    }

    void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsKeyboardFocusWithinProperty) RefreshSoon();
    }

    /// The notes are being written, not only read: the focus is in their text, or here.
    bool Writing => Editor?.IsKeyboardFocusWithin == true || IsKeyboardFocusWithin || styleMenu.IsOpen || moreMenu.IsOpen || linkBox.IsOpen;

    /// The editor, to act on where its caret is, or was left.
    NotesEditor? Ready()
    {
        if (Writing || Editor is not { } editor) return Editor;
        editor.FocusText();
        editor.BringTheCaretIntoView();
        return editor;
    }

    void Run(Tool tool)
    {
        if (Ready() is not { } editor) return;
        if (tool.Can?.Invoke(new Now(editor, editor.State)) != false)
        {
            tool.Run(editor);
            if (!linkBox.IsOpen) editor.FocusText();
        }
        Refresh(); // a button turns itself on: what the text is now has the last word
    }

    void Open(MenuFlyout menu, Button from)
    {
        if (menu.IsOpen)
        {
            menu.Hide();
            return;
        }
        if (Ready() is null) return;
        Refresh();
        menu.ShowAt(from);
    }

    void Closed(FlyoutBase flyout)
    {
        // from the bar the focus goes to the text, unless another box has opened, or another place was clicked
        if (Editor is not { } editor || TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement() is Visual focused && focused.FindAncestorOfType<PopupRoot>(true) is null
            && focused != NotesStyle && focused != more && !IsMine(focused)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!styleMenu.IsOpen && !moreMenu.IsOpen && !linkBox.IsOpen) editor.FocusText();
        });
    }

    bool IsMine(Visual focused) => this.IsVisualAncestorOf(focused);

    // ---- what is shown ----

    void OnStateChanged(object? sender, EventArgs e) => RefreshSoon();

    /// Once for all that changes together.
    void RefreshSoon()
    {
        if (refreshing) return;
        refreshing = true;
        Dispatcher.UIThread.Post(() =>
        {
            refreshing = false;
            Refresh();
        }, DispatcherPriority.Input);
    }

    void Refresh()
    {
        var now = Writing && Editor is { } editor ? new Now(editor, editor.State) : (Now?)null;
        Bar.Classes.Set("live", now is not null);
        foreach (var tool in tools)
        {
            var on = now is { } n && tool.IsOn?.Invoke(n) == true;
            var can = now is not { } m || tool.Can?.Invoke(m) != false;
            if (tool.Button is ToggleButton toggle) toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, on);
            else tool.Button.Classes.Set("on", on);
            tool.Button.IsEnabled = tool.Item.IsEnabled = can;
            if (tool.IsOn is not null && tool.Text != "link") (tool.Item.ToggleType, tool.Item.IsChecked) = (MenuItemToggleType.CheckBox, on);
        }
        more.Classes.Set("on", tools.Any(t => t.Item.IsVisible && (t.Button is ToggleButton { IsChecked: true } || t.Button.Classes.Contains("on"))));
        var style = now is { } shown ? shown.State.Style : NoteStyle.Text;
        StyleName.Text = NameOf(style);
        AutomationProperties.SetName(NotesStyle, Tr.Format("notes.format.style", NameOf(style)));
        NotesStyle.IsEnabled = now is not { } s || s.CanFormat;
        foreach (var (each, _, item) in styles) item.IsChecked = each == style;
    }

    /// What does not fit in one row goes to the "more" menu, the least used first.
    void Fit(double width)
    {
        var need = StyleWidth + 3 * DividerWidth + tools.Count * ToolWidth;
        var dropped = new HashSet<Tool>();
        if (need > width)
        {
            need += ToolWidth; // the menu's own button
            foreach (var tool in tools.Where(t => t.Drop is not null).OrderBy(t => t.Drop))
            {
                if (need <= width) break;
                dropped.Add(tool);
                need -= ToolWidth;
            }
        }
        foreach (var tool in tools)
        {
            tool.Button.IsVisible = !dropped.Contains(tool);
            tool.Item.IsVisible = dropped.Contains(tool);
        }
        more.IsVisible = dropped.Count > 0;
        Refresh();
    }

    // ---- focus and keys ----

    /// The press would give the focus to the button: the caret and the selection stay in the text.
    void LeaveTheFocus(object? sender, PointerPressedEventArgs e)
    {
        var buttons = Bar.Children.OfType<Button>().Where(b => b.Focusable).ToList();
        foreach (var button in buttons) button.Focusable = false;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var button in buttons) button.Focusable = true;
        });
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        OnShortcut(sender, e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Ready()?.FocusText();
            return;
        }
        if (e.Key == Key.Down && (e.Source == NotesStyle || e.Source == more))
        {
            e.Handled = true;
            Open(e.Source == more ? moreMenu : styleMenu, (Button)e.Source);
            return;
        }
        var row = Bar.Children.OfType<Button>().Where(b => b.IsVisible && b.IsEffectivelyEnabled).ToList();
        var at = row.FindIndex(b => b.IsFocused);
        if (at < 0) return;
        var to = e.Key switch { Key.Right => (at + 1) % row.Count, Key.Left => (at + row.Count - 1) % row.Count, Key.Home => 0, Key.End => row.Count - 1, _ => -1 };
        if (to < 0) return;
        e.Handled = true;
        row[to].Focus(NavigationMethod.Directional);
    }

    /// The keys of the tools, in the text as in the bar. One that can do nothing now is still the
    /// bar's: Ctrl+B in a title does not fold the sidebar.
    void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (tools.Find(t => t.Key?.Matches(e) == true) is { } tool)
        {
            e.Handled = true;
            Run(tool);
        }
        else if (styles.Find(s => s.Key?.Matches(e) == true) is { Key: not null } style)
        {
            e.Handled = true;
            Ready()?.SetStyle(style.Style);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == Shortcuts.Command)
        {
            e.Handled = true;
            Editor?.ToggleTicks();
        }
    }

    /// Shift+Tab in the text comes to the bar; Tab goes on past the notes.
    void OnMoveOn(object? sender, bool back)
    {
        if (back) FocusTheBar();
        else TopLevel.GetTopLevel(this)?.FocusManager.TryMoveFocus(NavigationDirection.Next);
    }

    void FocusTheBar()
    {
        var active = KeyboardNavigation.GetTabOnceActiveElement(Bar) as Button;
        (active is { IsVisible: true, IsEffectivelyEnabled: true } ? active : Bar.Children.OfType<Button>().First(b => b.IsVisible && b.IsEffectivelyEnabled)).Focus(NavigationMethod.Tab);
    }

    // ---- the link ----

    NotesLink? link;

    void AskForTheLink(NotesEditor editor)
    {
        link = editor.LinkToEdit();
        if (link is null) return;
        editor.Select(link.Start, link.Start + link.Length);
        linkText.Text = link.Text;
        linkAddress.Text = link.Url;
        linkRemove.IsVisible = link.Url.Length > 0;
        linkError.IsVisible = false;
        var button = tools.Find(t => t.Text == "link")!.Button;
        linkBox.ShowAt(button.IsVisible ? button : more);
        Dispatcher.UIThread.Post(() => (link.Text.Length > 0 ? linkAddress : linkText).Focus());
    }

    void ApplyTheLink()
    {
        if (link is null || NotesFormat.Address(linkAddress.Text ?? "") is not { } address)
        {
            linkError.IsVisible = true;
            linkAddress.Focus();
            return;
        }
        linkBox.Hide();
        Editor?.SetLink(link, (linkText.Text ?? "").Trim(), address);
    }
}
