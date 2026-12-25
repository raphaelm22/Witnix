using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The audio along the bottom, and the marks that say where the notes point to in it.
public class RecordingAudioTests : RecordingPageTests
{
    // what the notes say about the sentences at 10, 50 and 51 seconds
    const string Noted = "Prazo (00:10)\n\nRever 00:50 e 00:51";

    static Button[] Pins(Window w) => [.. All<Button>(w).Where(b => b.Classes.Contains("pin") && b.Opacity > 0)];
    static Button[] Marks(Window w) => [.. All<Button>(w).Where(b => b.Classes.Contains("mark"))];

    [Fact]
    public Task Each_time_in_the_notes_has_a_mark_over_the_audio_and_beside_its_sentence() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(notes: Noted, audio: 120);
        var rec = vm.Selected!;
        Assert.Equal([10.0, 50, 51], rec.Pins.Select(p => p.Seconds));
        // a second apart they would be one over the other: the first of the two shows
        var pins = Pins(window);
        Assert.Equal([10.0, 50], pins.Select(p => ((NotePin)p.Tag!).Seconds));
        var line = In(window, All<Timeline>(window).Single());
        Assert.Equal(line.X + line.Width * 50 / 120, In(window, pins[1]).Center.X, 1.0);

        // beside the sentences said then, on their own line
        var marks = Marks(window);
        Assert.Equal([rec.Segments[1], rec.Segments[5]], marks.Select(m => m.Tag));
        var said = All<TurnText>(window).Single(t => t.Turn == rec.Segments[1].Turn);
        Assert.Equal(In(window, said).Top, In(window, marks[0]).Top, 1.0);
        Assert.True(In(window, marks[0]).Left >= In(window, said).Right);

        rec.Notes = "nada";
        await SettleAsync();
        Assert.Empty(Pins(window));
        Assert.Empty(Marks(window));
        window.Close();
    });

    [Fact]
    public Task A_mark_goes_to_the_sentence_and_to_where_the_notes_say_it() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(turns: 60, notes: string.Join("\n\n", Enumerable.Repeat("Uma linha", 80)) + "\n\nRever 08:20", audio: 600);
        var rec = vm.Selected!;
        var notes = All<MarkdownView>(window).Single(v => v.Name == "NotesView").FindAncestorOfType<ScrollViewer>()!;
        Assert.Equal(0, notes.Offset.Y);

        Pins(window).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
        Assert.True(InSight(window, rec, 500));
        Assert.Equal(["Uma frase de teste."], All<TurnText>(window).Single(t => t.Turn == rec.Segments[50].Turn).On("Mark"));
        Assert.Contains("on", Pins(window).Single().Classes);
        Assert.True(notes.Offset.Y > 0);
        Assert.False(rec.Player.IsPlaying); // looking is not listening

        // from the sentence, to the notes
        notes.Offset = default;
        await SettleAsync();
        Marks(window).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
        Assert.True(notes.Offset.Y > 0);

        rec.Player.PlayFrom(20); // the audio is elsewhere: nothing is pointed at any more
        await SettleAsync();
        Assert.Null(rec.Hinted);
        window.Close();
    });

    [Fact]
    public Task The_audio_goes_where_it_is_pointed_at_or_the_arrows_say() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(audio: 120);
        var rec = vm.Selected!;
        var line = All<Timeline>(window).Single();
        var tip = line.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("timetip"));
        string?[] Told() => [.. tip.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)];
        Point At(double seconds) => In(window, line).Position + new Point(line.Bounds.Width * seconds / 120, 30);
        Assert.False(tip.IsVisible);

        window.MouseMove(At(12)); // over it: what is said then, before going there
        await SettleAsync();
        Assert.True(tip.IsVisible);
        Assert.Equal(["00:12", "SPEAKER_01"], [Told()[0], rec.Segments[1].Speaker]);
        Assert.Contains("Uma frase de teste.", Told()[1]);
        Assert.Equal(0, rec.Player.Position);
        window.MouseMove(At(7)); // between two sentences
        await SettleAsync();
        Assert.Equal("Silêncio", Told()[1]);

        window.MouseDown(At(60), MouseButton.Left);
        window.MouseUp(At(60), MouseButton.Left);
        await SettleAsync();
        Assert.Equal(60, rec.Player.Position, 0.5);
        window.MouseMove(new Point(5, 5));
        await SettleAsync();
        Assert.False(tip.IsVisible);

        foreach (var (key, to) in new[] { (PhysicalKey.Home, 0.0), (PhysicalKey.ArrowRight, 5), (PhysicalKey.PageUp, 20), (PhysicalKey.ArrowLeft, 15), (PhysicalKey.End, 120) })
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            Assert.Equal(to, rec.Player.Position, 0.01);
        }

        // a slider, for who reads the screen aloud
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(line.GetVisualChildren().OfType<Control>().First());
        Assert.Equal("Posição no áudio", peer.GetName());
        var range = Assert.IsAssignableFrom<Avalonia.Automation.Provider.IRangeValueProvider>(peer);
        Assert.Equal((0, 120, 120), (range.Minimum, range.Maximum, range.Value));
        range.SetValue(30);
        Assert.Equal(30, rec.Player.Position, 0.01);
        window.Close();
    });
}
