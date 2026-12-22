using System.Text;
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
        Assert.Contains("<h2>Ações</h2>", html);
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
}
