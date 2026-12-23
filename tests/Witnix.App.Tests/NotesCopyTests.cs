using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// "Copy notes": the formatted notes and their header on the clipboard.
public class NotesCopyTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-copy-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    async Task<(MainWindow Window, MainViewModel Vm)> OpenAsync(string notes, string[]? speakers = null,
        Dictionary<string, string>? names = null, string language = "pt-BR", bool continued = false)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_100000")).FullName);
        var started = new DateTime(2026, 10, 23, 10, 0, 0);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 30 * 60, new Dictionary<string, string>());
        if (continued)
        {
            meta.BeginPart(started.AddHours(26), 30 * 60);
            meta.EndPart(started.AddHours(26).AddMinutes(12), 12 * 60, new Dictionary<string, string>());
        }
        meta.Name = "Retro da Sprint";
        rec.WriteMetadata(meta);
        if (speakers is not null)
        {
            var t = Transcript.Create("pt", 2000);
            for (var i = 0; i < speakers.Length; i++) t.Add(i * 10, i * 10 + 4, "Uma frase.", speakers[i]);
            if (names is not null) rec.WriteSpeakerNames(names);
            rec.SaveTranscript(t);
        }
        if (notes.Length > 0) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);

        Tr.Instance.Use(language);
        var vm = new MainViewModel(new FakeHost(root), a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        Settle();
        return (window, vm);
    }

    static void Settle()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    static Button CopyButton(Window window) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NotesCopy");

    static async Task<(string Text, string Html)> CopyAsync(MainWindow window)
    {
        CopyButton(window).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        var data = await window.Clipboard!.TryGetDataAsync();
        var html = await data!.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(OperatingSystem.IsWindows() ? "HTML Format" : "public.html"));
        return ((await data!.TryGetValueAsync(DataFormat.Text))!.ReplaceLineEndings("\n"), Encoding.UTF8.GetString(html!));
    }

    [Fact]
    public Task The_button_puts_markdown_and_html_with_the_header_on_the_clipboard_and_says_so() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync("## Ações\n- **um**", ["SPEAKER_00", "SPEAKER_01", "SPEAKER_02", "Unknown"],
            new() { ["SPEAKER_00"] = "João" });

        var (text, html) = await CopyAsync(window);

        Assert.Equal("# Retro da Sprint\n\nsexta-feira, 23 de outubro de 2026 · 10:00 · 30 min\n\nParticipantes: João + 2 não identificados\n\n## Ações\n- **um**\n", text);
        Assert.Contains(">Ações</h2>", html);
        Assert.Contains("Participantes: João + 2 não identificados", html);
        Assert.Equal("Notas copiadas", vm.MoveNotice);
        window.Close();
    });

    [Theory]
    [InlineData(false)] // no transcript
    [InlineData(true)] // nobody named
    public Task Without_names_there_is_no_participants_line(bool transcribed) => Ui(async () =>
    {
        var (window, _) = await OpenAsync("x", transcribed ? ["SPEAKER_00"] : null);

        var (text, _) = await CopyAsync(window);

        Assert.Equal("# Retro da Sprint\n\nsexta-feira, 23 de outubro de 2026 · 10:00 · 30 min\n\nx\n", text);
        window.Close();
    });

    [Fact]
    public Task A_continued_meeting_has_its_first_start_and_the_length_of_the_audio_in_english_too() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync("x", ["SPEAKER_00", "SPEAKER_01"], new() { ["SPEAKER_00"] = "Ana" }, "en", continued: true);

        var (text, _) = await CopyAsync(window);

        Assert.Equal("# Retro da Sprint\n\nFriday, October 23, 2026 · 10:00 AM · 42 min\n\nParticipants: Ana + 1 unidentified\n\nx\n", text);
        Assert.Equal("Notes copied", vm.MoveNotice);
        window.Close();
    });

    [Fact]
    public Task The_button_is_off_while_there_are_no_notes() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync("");
        Assert.False(CopyButton(window).IsEffectivelyEnabled);

        vm.Selected!.Notes = "algo";
        Settle();
        Assert.True(CopyButton(window).IsEffectivelyEnabled);
        window.Close();
    });

    const string Written = "## Ações\n- [ ] **um**\n- [x] dois";

    static Button MoreButton(Window window) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NotesCopyMore");

    static async Task<(string Text, bool Html)> ClipboardAsync(MainWindow window)
    {
        var data = await window.Clipboard!.TryGetDataAsync();
        var html = await data!.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(OperatingSystem.IsWindows() ? "HTML Format" : "public.html"));
        return ((await data!.TryGetValueAsync(DataFormat.Text))!.ReplaceLineEndings("\n"), html is not null);
    }

    [Theory]
    [InlineData(0, true, "# Retro da Sprint\n\nsexta-feira, 23 de outubro de 2026 · 10:00 · 30 min\n\n## Ações\n- [ ] **um**\n- [x] dois\n")]
    [InlineData(1, false, "Retro da Sprint\nsexta-feira, 23 de outubro de 2026 · 10:00 · 30 min\n\nAções\n☐ um\n☑ dois\n")]
    [InlineData(2, false, "# Retro da Sprint\n\nsexta-feira, 23 de outubro de 2026 · 10:00 · 30 min\n\n## Ações\n- [ ] **um**\n- [x] dois\n")]
    public Task The_arrow_copies_formatted_without_formatting_or_as_markdown(int option, bool html, string expected) => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(Written);
        var items = ((MenuFlyout)MoreButton(window).Flyout!).Items.OfType<MenuItem>().ToList();
        Assert.Equal(3, items.Count);

        items[option].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle();

        Assert.Equal((expected, html), await ClipboardAsync(window));
        Assert.Equal("Notas copiadas", vm.MoveNotice);
        window.Close();
    });

    [Fact]
    public Task The_arrow_opens_and_chooses_with_the_keyboard() => Ui(async () =>
    {
        var (window, _) = await OpenAsync(Written);
        var more = MoreButton(window);
        Assert.True(more.Focus(NavigationMethod.Tab));

        Press(window, PhysicalKey.Enter);
        Assert.True(more.Flyout!.IsOpen);
        var items = ((MenuFlyout)more.Flyout).Items.OfType<MenuItem>().ToList();
        Assert.Equal([true, false, false], items.Select(i => i.IsSelected)); // opens on the first
        Press(window, PhysicalKey.ArrowDown);
        Assert.Equal([false, true, false], items.Select(i => i.IsSelected));
        Press(window, PhysicalKey.Enter);

        Assert.False(more.Flyout.IsOpen);
        Assert.True(more.IsFocused); // back where it was
        var (text, html) = await ClipboardAsync(window);
        Assert.StartsWith("Retro da Sprint\n", text);
        Assert.False(html);
        window.Close();

        // to whichever window has the focus: the menu may be one of its own
        static void Press(MainWindow window, PhysicalKey key)
        {
            var target = TopLevel.GetTopLevel((Visual?)window.FocusManager?.GetFocusedElement()) ?? window;
            target.KeyPressQwerty(key, RawInputModifiers.None);
            target.KeyReleaseQwerty(key, RawInputModifiers.None);
            Settle();
        }
    });

    [Fact]
    public Task The_arrow_is_off_while_there_are_no_notes() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync("");
        Assert.False(MoreButton(window).IsEffectivelyEnabled);

        vm.Selected!.Notes = "algo";
        Settle();
        Assert.True(MoreButton(window).IsEffectivelyEnabled);
        window.Close();
    });

    /// The arrow made the toolbar wider: at the notes' own width the title is whole, at the least
    /// one every button is still inside the panel.
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en")]
    public Task The_title_and_the_toolbar_fit_in_a_narrow_panel(string language) => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(Written, language: language);
        var title = window.FindDescendant<TextBlock>("NotesTitle")!;
        var expand = window.FindDescendant<Button>("NotesExpand")!;
        var panel = expand.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("panel"));

        foreach (var saved in new[] { true, false })
        {
            if (!saved) vm.Selected!.Notes += "x";
            Assert.Equal(saved, vm.Selected!.NotesSaved);
            foreach (var width in new[] { UiSettings.MinNotesWidth, UiSettings.DefaultNotesWidth, 383, 384, 460 })
            {
                vm.Selected!.NotesPanelWidth = width;
                Settle();
                Assert.True(expand.TranslatePoint(new Point(expand.Bounds.Width, 0), panel)!.Value.X <= width, $"{width}: the last button is outside");
                if (width == UiSettings.MinNotesWidth) continue;
                var whole = new TextBlock { Text = title.Text, FontSize = title.FontSize, FontWeight = title.FontWeight, FontFamily = title.FontFamily, LetterSpacing = title.LetterSpacing };
                whole.Measure(Size.Infinity);
                Assert.True(title.Bounds.Width >= whole.DesiredSize.Width, $"{width}: the title has {title.Bounds.Width} of {whole.DesiredSize.Width}");
            }
        }
        window.Close();
    });

    [Fact]
    public Task Saved_or_not_is_a_sign_in_a_narrow_panel_and_words_in_a_wide_one() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(Written);
        var rec = vm.Selected!;
        var words = window.FindDescendant<Panel>("NotesStateWords")!;
        string? Shown() => words.IsEffectivelyVisible ? words.Children.OfType<TextBlock>().Single(t => t.IsVisible).Text : null;
        // what a screen reader says, the words shown or not
        string? Said() => new[] { "NotesSavedSign", "NotesUnsavedSign" }.Select(n => window.FindDescendant<Control>(n)!).Where(c => c.IsEffectivelyVisible)
            .Select(ControlAutomationPeer.CreatePeerForElement).Single(p => p.IsContentElement()).GetName();

        Assert.Equal((null, "Salvas"), (Shown(), Said())); // at the panel's own width
        rec.NotesPanelWidth = 384;
        Settle();
        Assert.Equal(("Salvas", "Salvas"), (Shown(), Said()));
        rec.Notes += "x";
        Settle();
        Assert.Equal(("Não salvas", "Não salvas"), (Shown(), Said()));
        rec.NotesPanelWidth = UiSettings.DefaultNotesWidth;
        Settle();
        Assert.Equal((null, "Não salvas"), (Shown(), Said()));
        rec.NotesExpanded = true; // the whole view: there is room
        Settle();
        Assert.Equal(("Não salvas", "Não salvas"), (Shown(), Said()));
        window.Close();
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task A_clipboard_that_fails_says_why_and_not_that_the_notes_were_copied(int option) => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(Written);
        window.NotesClipboard = DispatchProxy.Create<IClipboard, HeldClipboard>();

        ((MenuFlyout)MoreButton(window).Flyout!).Items.OfType<MenuItem>().ElementAt(option).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle();

        Assert.Equal(Tr.Format("error.copy_notes", "held"), vm.Error);
        Assert.NotEqual("Notas copiadas", vm.MoveNotice);
        window.Close();
    });

    /// Another program holds the clipboard.
    public class HeldClipboard : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException("held");
    }
}
