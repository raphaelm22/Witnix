using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mavalonia.Markdown.Controls;
using Mavalonia.Markdown.Controls.Rendered;
using Mavalonia.Markdown.Rendering.Texts;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The notes, read and written in one place, and the bar over them.
public class NotesEditorTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-notes-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    RecordingFolder Make(string name, string notes, bool audio = false)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var started = new DateTime(2026, 10, 23, 10, 0, 0);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 30 * 60, new Dictionary<string, string>());
        meta.Name = name;
        rec.WriteMetadata(meta);
        if (audio) File.WriteAllBytes(rec.PathOf("combined_audio.wav"), []);
        if (notes.Length > 0) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);
        return rec;
    }

    sealed record Opened(MainWindow Window, MainViewModel Vm, FakeHost Host, RecordingFolder Folder, FakePlayer Player)
    {
        public RecordingViewModel Rec => Vm.Selected!;
        public NotesEditor Editor => Window.FindDescendant<NotesEditor>("NotesEditor")!;
        public NotesFormatBar Bar => Window.FindDescendant<NotesFormatBar>("NotesFormat")!;
        public Button Tool(string name) => Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
        public List<string> Saved => [.. Host.Calls.Where(c => c.StartsWith("notes ", StringComparison.Ordinal)).Select(c => c[6..])];
        public bool InTheText => Window.FocusManager!.GetFocusedElement() is RenderedEditorView;
        public string? Focused => Window.FocusManager!.GetFocusedElement() is Control c ? c.Name ?? c.GetType().Name : null;
        public string Selected => Rec.Notes[Editor.SelectionStart..Editor.SelectionEnd];

        /// Selects the text, or puts the caret after it, writing.
        public void Write(string? select = null, bool after = false)
        {
            var at = select is null ? Rec.Notes.Length : Rec.Notes.IndexOf(select, StringComparison.Ordinal);
            Editor.Select(after ? at + select!.Length : at, at + (select?.Length ?? 0));
            Editor.FocusText();
            Run();
        }

        public void Click(string tool)
        {
            var button = Tool(tool);
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), Window)!.Value;
            ClickAt(at);
        }

        public void ClickAt(Point at)
        {
            Window.MouseMove(at);
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Run();
        }

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Run();
        }

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Run();
        }
    }

    static void Run()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// What appears slides into its place: for what looks at where things are.
    static async Task SettleAsync()
    {
        Run();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Run();
    }

    async Task<Opened> OpenAsync(string notes, bool audio = false, string language = "pt-BR", double width = 1240)
    {
        var folder = Make("recording_20261023_100000", notes, audio);
        Tr.Instance.Use(language);
        var player = new FakePlayer();
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), player);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = 800 };
        window.Show();
        Run();
        return new Opened(window, vm, host, folder, player);
    }

    /// A link opens and a time plays with a click, and that is not writing: the keys stay whose they were.
    [Fact]
    public Task Following_a_link_or_a_time_does_not_start_to_write() => Ui(async () =>
    {
        var o = await OpenAsync("um [site **oficial**](https://example.com/a) às 00:53 [nota](outra.md)\n\n<https://example.com/b>", audio: true);
        List<string> opened = [];
        o.Editor.OpenLink = uri => { opened.Add(uri.ToString()); return Task.FromResult(true); };
        var view = o.Editor.GetVisualDescendants().OfType<RenderedEditorView>().Single();
        var search = o.Window.FindDescendant<TextBox>("SearchBox")!;
        search.Focus();
        Run();

        o.Window.MouseMove(o.Window.PointAt("oficial"));
        Run();
        Assert.Equal("https://example.com/a", ToolTip.GetTip(view));
        o.Window.MouseMove(o.Window.PointAt("0:53"));
        Run();
        Assert.Equal("Ouvir a partir de 00:53", ToolTip.GetTip(view));
        o.Window.MouseMove(o.Window.PointAt("nota"));
        Run();
        Assert.Null(ToolTip.GetTip(view));

        o.ClickAt(o.Window.PointAt("oficial"));
        o.ClickAt(o.Window.PointAt("example.com/b"));
        o.ClickAt(o.Window.PointAt("0:53"));
        Assert.Equal(["https://example.com/a", "https://example.com/b"], opened);
        Assert.Equal(53, o.Player.Position);
        Assert.True(search.IsFocused);

        o.ClickAt(o.Window.PointAt("nota")); // it leads to nothing that opens: the caret goes there
        Assert.True(o.InTheText);
        Assert.Equal(2, opened.Count);
        o.ClickAt(o.Window.PointAt("oficial")); // writing, it opens and the writing goes on
        Assert.Equal(3, opened.Count);
        Assert.True(o.InTheText);
        o.Window.Close();
    });

    /// A picture shows where it is written; of one that is not there, or not the recording's, its name.
    [Fact]
    public Task Pictures_show_and_open_with_a_click() => Ui(async () =>
    {
        var o = await OpenAsync("Pauta\n\n![](screenshots/um.png)\n\n![fora](../outside.png)\n\n- [ ] ver ![](nada.png)\n\nfim");
        var file = Path.Combine(o.Folder.Directory, "screenshots", "um.png");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Screenshots.WritePng(new Native.ScreenCapture.Shot(64, 48, new byte[64 * 48 * 4]), file);
        File.Copy(file, Path.Combine(root, "outside.png"));
        List<string> opened = [];
        o.Editor.OpenFile = opened.Add;
        o.Editor.Folder = null; // the file is there only now
        o.Editor.Folder = o.Folder.Directory;
        await Until(() => o.Editor.Shown().Count(c => c == '\uFFFC') == 3);
        Assert.DoesNotContain("![", o.Editor.Shown());
        Screenshot(o.Window, "notes-pictures");

        var picture = o.Window.PointAt("![](screenshots") + new Point(20, 0);
        o.Window.MouseMove(picture);
        Run();
        Assert.Equal("um.png", ToolTip.GetTip(o.Editor.GetVisualDescendants().OfType<RenderedEditorView>().Single()));
        o.ClickAt(picture);
        Assert.Equal([file], opened);
        Assert.False(o.InTheText);
        o.ClickAt(o.Window.PointAt("![fora]") + new Point(4, 0)); // out of the folder: only a name, which opens nothing
        Assert.Equal([file], opened);
        Assert.Empty(o.Saved);
        o.Window.Close();
    });

    /// Two meetings can have a picture of the same name.
    [Fact]
    public Task Each_recording_shows_its_own_pictures_from_the_top() => Ui(async () =>
    {
        const string notes = "![](shot.png)";
        var lines = string.Concat(Enumerable.Repeat("\n\nlinha", 80));
        var other = Make("recording_20261024_100000", notes + lines);
        Screenshots.WritePng(new Native.ScreenCapture.Shot(64, 48, new byte[64 * 48 * 4]), other.PathOf("shot.png"));
        var o = await OpenAsync(notes + lines);
        Screenshots.WritePng(new Native.ScreenCapture.Shot(64, 200, new byte[64 * 200 * 4]), o.Folder.PathOf("shot.png"));
        double Height() => o.Window.PointAt("linha").Y - o.Window.PointAt(0).Y;

        o.Vm.SelectedItem = o.Vm.Recordings.First(r => r.Directory == other.Directory);
        Run();
        await Until(() => o.Editor.Shown()[0] == '\uFFFC');
        Run();
        var first = Height();
        o.Editor.Scroll().Offset = new Vector(0, 300);
        Run();
        o.Vm.SelectedItem = o.Vm.Recordings.First(r => r.Directory == o.Folder.Directory);
        Run();
        Assert.Equal(0, o.Editor.Scroll().Offset.Y);
        await Until(() => o.Editor.Shown()[0] == '\uFFFC' && Height() != first);
        o.Window.Close();
    });

    static async Task CopyAsync(Opened o, params DataTransferItem[] items)
    {
        var data = new DataTransfer();
        foreach (var item in items) data.Add(item);
        await o.Window.Clipboard!.SetDataAsync(data);
    }

    static Bitmap Blank(int width, int height) => new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

    static string[] Pictures(Opened o) =>
        Directory.Exists(o.Folder.PathOf(Screenshots.Folder)) ? [.. Directory.GetFiles(o.Folder.PathOf(Screenshots.Folder)).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)] : [];

    /// A picture that was copied is saved with the recording and shows where the caret is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_picture_is_pasted_at_the_caret(bool menu) => Ui(async () =>
    {
        var o = await OpenAsync("antes\n\ndepois");
        using var copied = Blank(64, 48);
        await CopyAsync(o, DataTransferItem.Create(DataFormat.Bitmap, copied));
        o.Write("antes", after: true);

        if (menu) ((MenuFlyout)o.Editor.Box().ContextFlyout!).Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Colar")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        else o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Editor.Shown().Contains('\uFFFC'));

        var name = Assert.Single(Pictures(o));
        Assert.Matches(@"^picture_\d{8}_\d{6}\.png$", name);
        Assert.Equal($"antes![](screenshots/{name})\n\ndepois", o.Rec.Notes);
        using (var saved = new Bitmap(o.Folder.PathOf($"screenshots/{name}"))) Assert.Equal(new PixelSize(64, 48), saved.PixelSize);
        o.Type(" fim"); // the caret is after it
        Assert.Equal($"antes![](screenshots/{name}) fim\n\ndepois", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("antes\n\ndepois", o.Rec.Notes);
        o.Window.Close();
    });

    /// Files copied in the system's file manager: the pictures among them, each as it is.
    [Fact]
    public Task Files_of_pictures_are_pasted() => Ui(async () =>
    {
        var o = await OpenAsync("");
        var png = Path.Combine(root, "foto (1).PNG");
        Screenshots.WritePng(new Native.ScreenCapture.Shot(8, 8, new byte[8 * 8 * 4]), png);
        var text = Path.Combine(root, "leia.txt");
        File.WriteAllText(text, "não");
        o.Write();
        await CopyAsync(o, DataTransferItem.CreateFile(CopiedFile.At(png)), DataTransferItem.CreateFile(CopiedFile.At(text)), DataTransferItem.CreateFile(CopiedFile.At(png)));
        o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Editor.Shown().Count(c => c == '\uFFFC') == 2);
        var names = Pictures(o);
        Assert.Equal(2, names.Length);
        Assert.All(names, n => Assert.Equal(File.ReadAllBytes(png), File.ReadAllBytes(o.Folder.PathOf($"screenshots/{n}"))));
        Assert.Equal(names.Select(n => $"![](screenshots/{n})").Order(StringComparer.Ordinal), o.Rec.Notes.Split("\n\n").Order(StringComparer.Ordinal));

        var notes = o.Rec.Notes;
        await CopyAsync(o, DataTransferItem.CreateFile(CopiedFile.At(text))); // no picture
        o.Press(Key.V, RawInputModifiers.Control);
        await SettleAsync();
        Assert.Equal((notes, 2), (o.Rec.Notes, Pictures(o).Length));
        o.Window.Close();
    });

    /// Avalonia lets no one else write a file of its own.
    public class CopiedFile : DispatchProxy
    {
        string path = "";

        public static IStorageFile At(string path)
        {
            var file = Create<IStorageFile, CopiedFile>();
            ((CopiedFile)(object)file).path = path;
            return file;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            "get_Path" => new Uri(path),
            "get_Name" => Path.GetFileName(path),
            _ => null,
        };
    }

    /// The cells of a spreadsheet come as text and as a picture of them.
    [Fact]
    public Task Text_beside_a_picture_is_what_is_pasted() => Ui(async () =>
    {
        var o = await OpenAsync("um ");
        using var copied = Blank(8, 8);
        var both = DataTransferItem.Create(DataFormat.Bitmap, copied);
        both.SetText("dois");
        await CopyAsync(o, both);
        o.Write();
        o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Rec.Notes != "um ");
        Assert.Equal("um dois", o.Rec.Notes);
        Assert.Empty(Pictures(o));
        o.Window.Close();
    });

    /// In code its Markdown would show: it goes after it.
    [Fact]
    public Task A_picture_pasted_in_code_goes_after_it() => Ui(async () =>
    {
        var o = await OpenAsync("```\num\ndois\n```\n\nfim");
        using var copied = Blank(8, 8);
        await CopyAsync(o, DataTransferItem.Create(DataFormat.Bitmap, copied));
        o.Write("um", after: true);
        o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Editor.Shown().Contains('\uFFFC'));
        Assert.Equal($"```\num\ndois\n```\n\n![](screenshots/{Assert.Single(Pictures(o))})\n\nfim", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task A_picture_that_can_not_be_saved_says_why() => Ui(async () =>
    {
        var o = await OpenAsync("um");
        File.WriteAllText(o.Folder.PathOf(Screenshots.Folder), "a file where the folder would be");
        using var copied = Blank(8, 8);
        await CopyAsync(o, DataTransferItem.Create(DataFormat.Bitmap, copied));
        o.Write();
        o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Vm.Error is not null);
        Assert.StartsWith("Não foi possível colar a imagem: ", o.Vm.Error);
        Assert.Equal("um", o.Rec.Notes);
        o.Window.Close();
    });

    /// A picture pushes the caret down once it is there.
    [Fact]
    public Task The_caret_after_a_picture_pasted_is_in_sight() => Ui(async () =>
    {
        var o = await OpenAsync(string.Join("\n\n", Enumerable.Repeat("linha", 40)));
        using var copied = Blank(200, 400);
        await CopyAsync(o, DataTransferItem.Create(DataFormat.Bitmap, copied));
        o.Write();
        o.Press(Key.V, RawInputModifiers.Control);
        await Until(() => o.Editor.Shown().Contains('\uFFFC'));
        await SettleAsync();
        var (box, scroll) = (o.Editor.Box(), o.Editor.Scroll());
        var bottom = box.TranslatePoint(box.CaretRectangle.BottomLeft, scroll)!.Value.Y;
        Assert.InRange(bottom, 0, scroll.Viewport.Height);
        Screenshot(o.Window, "notes-pasted");
        o.Window.Close();
    });

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Run();
        }
        Assert.True(done());
    }

    /// The line over what was added shows as a title, and as it is written while the caret is in it.
    [Fact]
    public Task The_title_of_what_was_added_shows_as_one_until_it_is_written_in() => Ui(async () =>
    {
        const string title = "Resumo · Claude · 11:40"; // it fits in a line
        var o = await OpenAsync($"um\n\n── {title} ──\nTudo certo às 02:30.", audio: true);
        Assert.Equal([title], o.Editor.Titles());
        Assert.Equal(["02:30"], o.Editor.Times()); // the hour in the title is not a place in the audio
        var below = o.Window.PointAt("Tudo");
        Screenshot(o.Window, "notes-title");

        o.ClickAt(o.Window.PointAt("Claude"));
        Assert.True(o.InTheText);
        Assert.Empty(o.Editor.Titles());
        Assert.Equal(below, o.Window.PointAt("Tudo"));
        Screenshot(o.Window, "notes-title-written");
        o.Press(Key.Down);
        Assert.Equal([title], o.Editor.Titles());
        o.Press(Key.Up);
        o.Type("!");
        Assert.Empty(o.Editor.Titles());
        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus(); // the caret stays there, and nobody is writing
        Run();
        Assert.Single(o.Editor.Titles());
        o.Window.Close();
    });

    /// What is done is struck through, as soon as it is ticked.
    [Fact]
    public Task A_task_that_is_done_is_struck_through() => Ui(async () =>
    {
        var o = await OpenAsync("- [x] **contrato** assinado às 02:30\n- [ ] proposta\n- item", audio: true);
        Assert.Equal(["**contrato** assinado às 02:30"], o.Editor.Struck());
        Screenshot(o.Window, "notes-done");
        o.ClickAt(o.Window.PointAt("proposta") - new Point(14, 0));
        Assert.Equal(["**contrato** assinado às 02:30", "proposta"], o.Editor.Struck());
        o.ClickAt(o.Window.PointAt("**contrato") - new Point(14, 0));
        Assert.Equal(["proposta"], o.Editor.Struck());
        o.Window.Close();
    });

    /// The box of a task is the app's, right over the editor's, and there is no bullet beside it.
    [Theory]
    [InlineData(ThemeChoice.Dracula)]
    [InlineData(ThemeChoice.Hero)]
    public Task A_task_shows_the_box_of_the_app_and_no_bullet(ThemeChoice theme) => Ui(async () =>
    {
        Themes.Apply(theme);
        try
        {
            var o = await OpenAsync("- [x] feita\n- [ ] aberta\n- item\n\n1. [x] numerada\n\n> - [ ] citada");
            var accent = ((ISolidColorBrush)Themes.Brush("Accent")).Color;
            Screenshot(o.Window, $"notes-boxes-{theme}");
            // the editor's own box is in the color of the text: nothing else there is this dark, or this light
            bool OfTheEditor(Color c) => theme == ThemeChoice.Hero ? c.R < 90 && c.G < 90 && c.B < 90 : c.R > 200 && c.G > 200 && c.B > 200;
            List<Color> Beside(string text, double from, double to)
            {
                var at = o.Window.PointAt(text);
                return Pixels(o.Window, new Rect(at.X + from, at.Y - 9, to - from, 18));
            }

            foreach (var task in new[] { "feita", "aberta", "numerada", "citada" })
                Assert.DoesNotContain(Beside(task, -19, -3), OfTheEditor);
            foreach (var (task, done) in new[] { ("feita", true), ("aberta", false), ("numerada", true), ("citada", false) })
                Assert.Equal(done, Beside(task, -19, -3).Count(c => c == accent) > 40);
            // where the bullet was there is only the panel; what is drawn over it can round to one more
            var panel = ((ISolidColorBrush)Themes.Brush("SurfaceLow")).Color;
            bool Empty(Color c) => Math.Abs(c.R - panel.R) < 3 && Math.Abs(c.G - panel.G) < 3 && Math.Abs(c.B - panel.B) < 3;
            foreach (var task in new[] { "feita", "aberta", "citada" }) Assert.All(Beside(task, -36, -20), c => Assert.True(Empty(c)));
            Assert.Contains(Beside("item", -18, -3), c => !Empty(c));
            Assert.Contains(Beside("numerada", -36, -20), c => !Empty(c)); // its number is there
            o.Window.Close();
        }
        finally
        {
            Themes.Apply(ThemeChoice.Dracula);
        }
    });

    /// Short notes: a picture that loads pushes the text down, and what is drawn over it goes along.
    [Fact]
    public Task What_is_drawn_over_the_text_follows_it_when_a_picture_loads() => Ui(async () =>
    {
        var o = await OpenAsync("![](shot.png)\n\n- [x] feita");
        var accent = ((ISolidColorBrush)Themes.Brush("Accent")).Color;
        var before = o.Window.PointAt("feita");
        // the middle of what is in the color of a box that is ticked, from the top of the window
        double Box()
        {
            const int width = 16;
            var rows = Pixels(o.Window, new Rect(Math.Round(before.X) - 19, 0, width, 700)).Select((c, i) => (c, y: i / width)).Where(p => p.c == accent && p.y > 270).ToList();
            return rows.Count == 0 ? 0 : rows.Average(p => p.y);
        }
        Assert.InRange(Box(), before.Y - 3, before.Y + 3);

        Screenshots.WritePng(new Native.ScreenCapture.Shot(64, 120, new byte[64 * 120 * 4]), o.Folder.PathOf("shot.png"));
        o.Editor.Folder = null;
        o.Editor.Folder = o.Folder.Directory;
        for (var i = 0; i < 20; i++) // nothing here touches the notes: that would draw all of it again
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Run();
        }
        var drawn = Box();
        var after = o.Window.PointAt("feita");
        Assert.True(after.Y > before.Y + 50);
        Assert.InRange(drawn, after.Y - 3, after.Y + 3);
        o.Window.Close();
    });

    /// What is drawn over the text is drawn also right after an edit, before the text is read again.
    [Fact]
    public Task Drawing_right_after_any_edit_does_not_fail() => Ui(async () =>
    {
        var o = await OpenAsync("# t\n\n- [x] **a** 02:30\n- [ ] \n  - [ ] b\n\n── Ata · Claude · 11:40 ──\nfim ![](x.png)\n\n1. [x] c\n- [ ] ", audio: true);
        var random = new Random(27);
        string[] pieces = ["", "", "", "a", " ", "\n", "\n\n", "- [ ] ", "[x]", "]", "── a ──", "02:30", "`", "```\n", "> ", "**", "![](y.png)", "|a|b|\n|-|-|\n"];
        var box = o.Editor.Box();
        o.Editor.FocusText();
        for (var i = 0; i < Runs; i++)
        {
            var notes = box.Document.Text;
            var at = random.Next(notes.Length + 1);
            // from the end too: there what has moved has nothing after it
            if (i % 3 == 0) at = Math.Max(0, notes.Length - random.Next(5));
            var length = Math.Min(random.Next(6), notes.Length - at);
            var piece = pieces[random.Next(pieces.Length)];
            try
            {
                box.Document.Replace(at, length, piece);
                o.Editor.Select(random.Next(box.Document.TextLength + 1), random.Next(box.Document.TextLength + 1));
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Render); // marks are found again later, in the background
                if (i % 4 == 0) Run();
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"{i}: {System.Text.Json.JsonSerializer.Serialize(notes)} [{at},{length}] {System.Text.Json.JsonSerializer.Serialize(piece)}", e);
            }
        }
        o.Window.Close();
    });

    static int Runs => int.TryParse(Environment.GetEnvironmentVariable("WITNIX_RANDOM_RUNS"), out var n) ? n : 400;

    static List<Color> Pixels(Window window, Rect place)
    {
        Run();
        using var shot = window.CaptureRenderedFrame()!;
        var area = PixelRect.FromRect(place, 1);
        var bytes = new byte[area.Width * area.Height * 4];
        var pinned = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { shot.CopyPixels(area, pinned.AddrOfPinnedObject(), bytes.Length, area.Width * 4); }
        finally { pinned.Free(); }
        var red = shot.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 2;
        return [.. bytes.Chunk(4).Select(p => Color.FromRgb(p[red], p[1], p[2 - red]))];
    }

    /// "See in the notes" and the marks on the audio bring the place into sight, moving no caret.
    [Fact]
    public Task A_time_and_what_was_added_last_come_into_sight() => Ui(async () =>
    {
        var lines = string.Concat(Enumerable.Repeat("\n\nlinha", 60));
        var o = await OpenAsync($"início{lines}\n\nver 02:30, e de novo 02:30{lines}\n\n── Ata · Claude Code · 2026-12-08 11:40 ──\nDecidido.{lines}", audio: true);
        o.Write("início");
        var scroll = o.Editor.Scroll();
        double Y(string text) => o.Window.PointAt(text).Y - scroll.TranslatePoint(default, o.Window)!.Value.Y;
        Assert.True(Y("02:30") > scroll.Viewport.Height);

        o.Editor.ShowTime(150);
        await SettleAsync();
        Assert.InRange(Y("02:30"), 0, scroll.Viewport.Height);
        var place = scroll.Offset;
        o.Editor.ShowTime(150); // in sight already
        await SettleAsync();
        Assert.Equal(place, scroll.Offset);

        Assert.Single(o.Editor.Lit()); // the first of the two

        await o.Window.ShowLastAddedNotesAsync();
        await SettleAsync();
        Assert.InRange(Y("── Ata"), 0, 60);
        Assert.Equal("início", o.Selected);
        Assert.Empty(o.Saved);
        o.Window.Close();
    });

    /// Left alone, the caret is at the end of the notes, also of what is added to them.
    [Fact]
    public Task The_bar_writes_after_what_was_added_when_nobody_was_writing() => Ui(async () =>
    {
        const string block = "\n\n── Ata · Claude Code · 2026-12-08 11:40 ──\nDecidido.";
        var o = await OpenAsync("um", audio: true);
        File.WriteAllText(o.Folder.PathOf(RecordingFolder.NotesFile), "um" + block);
        o.Rec.Reload();
        Run();
        o.Rec.Player.PlayFrom(125);
        o.Click("NotesInsertTime");
        Assert.Equal("um" + block + " [02:05] ", o.Rec.Notes);
        o.Window.Close();
    });

    /// AC1, AC6: only the formatted text is seen while writing, and Ctrl+B is bold there.
    [Fact]
    public Task Writing_shows_the_notes_formatted() => Ui(async () =>
    {
        var o = await OpenAsync("# Metas\n- **um** e dois\n- [ ] tarefa\n");
        o.ClickAt(o.Window.PointAt("dois") + new Point(80, 0)); // beside the line: at its end

        Assert.Equal("RenderedView", o.Focused);
        var shown = o.Editor.Shown();
        Assert.DoesNotContain("#", shown);
        Assert.DoesNotContain("*", shown);
        Assert.DoesNotContain("[ ]", shown);

        var folded = o.Vm.SidebarCollapsed;
        o.Press(Key.B, RawInputModifiers.Control);
        o.Type("três");
        Assert.Equal("# Metas\n- **um** e dois**três**\n- [ ] tarefa\n", o.Rec.Notes);
        Assert.Equal(folded, o.Vm.SidebarCollapsed);
        o.Window.Close();
    });

    /// AC2: what is not changed is not written.
    [Theory]
    [InlineData("um\r\ndois\r\n\r\n* a\r\n\r\n\r\n__b__ \\* &amp;  \r\nTítulo\r\n===\r\n")]
    [InlineData("\n\n  recuado\n\ttab\n1) um\n")]
    public Task Going_in_and_out_leaves_the_file_as_it_was(string notes) => Ui(async () =>
    {
        var o = await OpenAsync(notes);
        o.Write();
        o.Press(Key.Left);
        Assert.Equal(notes, o.Rec.Notes);
        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus();
        Run();

        Assert.Empty(o.Saved);
        o.Window.Close();
    });

    /// AC3
    [Fact]
    public Task Bold_twice_goes_and_comes_with_the_word_selected() => Ui(async () =>
    {
        var o = await OpenAsync("um dois três");
        o.Write("dois");

        o.Click("NotesBold");
        Assert.Equal("um **dois** três", o.Rec.Notes);
        Assert.Contains("dois", o.Selected);
        Assert.True(((ToggleButton)o.Tool("NotesBold")).IsChecked);
        Assert.True(o.InTheText);

        o.Click("NotesBold");
        Assert.Equal("um dois três", o.Rec.Notes);
        Assert.Equal("dois", o.Selected);
        Assert.False(((ToggleButton)o.Tool("NotesBold")).IsChecked);
        Assert.True(o.InTheText);
        o.Window.Close();
    });

    /// The bar shows no state while the notes are only read, and acts on what was left selected in them.
    [Fact]
    public Task The_bar_formats_what_is_selected_with_the_mouse() => Ui(async () =>
    {
        var o = await OpenAsync("- um **dois** três\n- quatro");
        Assert.False(((ToggleButton)o.Tool("NotesList")).IsChecked);
        o.Window.MouseDown(o.Window.PointAt("três"), MouseButton.Left);
        o.Window.MouseMove(o.Window.PointAt("ês\n"));
        o.Window.MouseMove(o.Window.PointAt("\n- quatro"));
        o.Window.MouseUp(o.Window.PointAt("\n- quatro"), MouseButton.Left);
        Run();
        Assert.Equal("três", o.Selected);
        Assert.True(((ToggleButton)o.Tool("NotesList")).IsChecked);
        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus();
        Run();
        Assert.False(((ToggleButton)o.Tool("NotesList")).IsChecked);

        o.Click("NotesItalic");

        Assert.True(o.InTheText);
        Assert.Equal("- um **dois** *três*\n- quatro", o.Rec.Notes);
        o.Window.Close();
    });

    /// AC4
    [Fact]
    public Task A_click_in_the_box_ticks_the_task() => Ui(async () =>
    {
        var o = await OpenAsync("- [ ] comprar pão");
        o.Write();
        o.ClickAt(o.Window.PointAt(6) - new Point(14, 0));
        Assert.Equal("- [x] comprar pão", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("- [ ] comprar pão", o.Rec.Notes);
        o.Press(Key.Enter, RawInputModifiers.Control);
        Assert.Equal("- [x] comprar pão", o.Rec.Notes);
        o.Window.Close();
    });

    /// AC5: what an agent adds comes in at the end, and it is what was typed that is undone.
    [Fact]
    public Task What_is_added_meanwhile_moves_nothing() => Ui(async () =>
    {
        const string block = "\n\n── Resumo · Claude Code · 2026-12-08 11:40 ──\nTudo certo.";
        var o = await OpenAsync("um dois");
        o.Write("um", after: true);
        o.Type(" e meio");
        Assert.Equal("um e meio dois", o.Rec.Notes);
        var caret = o.Editor.SelectionStart;

        File.WriteAllText(o.Folder.PathOf(RecordingFolder.NotesFile), "um dois" + block);
        o.Rec.Reload();
        Run();

        Assert.Equal("um e meio dois" + block, o.Rec.Notes);
        Assert.Equal((caret, caret), (o.Editor.SelectionStart, o.Editor.SelectionEnd));
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes); // nothing more to undo
        o.Type("!");
        Assert.Equal("um! dois" + block, o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes);
        o.Window.Close();
    });

    /// "See in the notes", of a prompt that ended while they were being written.
    [Fact]
    public Task Seeing_what_was_added_saves_what_is_being_written() => Ui(async () =>
    {
        const string block = "\n\n── Ata · Claude Code · 2026-12-08 11:40 ──\nTudo certo.";
        var o = await OpenAsync("um dois");
        o.Write("um", after: true);
        o.Type(" e meio");
        File.WriteAllText(o.Folder.PathOf(RecordingFolder.NotesFile), "um dois" + block);
        o.Rec.Reload();
        Run();

        await o.Window.ShowLastAddedNotesAsync();
        Run();

        Assert.Equal(["um e meio dois" + block], o.Saved);
        Assert.Equal(["Ata · Claude Code · 2026-12-08 11:40"], o.Editor.Titles());
        o.Window.Close();
    });

    [Fact]
    public Task Undoing_never_brings_the_notes_of_another_recording() => Ui(async () =>
    {
        Make("recording_20261024_100000", "outra");
        var o = await OpenAsync("um");
        var first = o.Rec;
        var before = first.Notes;
        o.Write();
        o.Type("!");
        o.Vm.SelectedItem = o.Vm.Recordings.First(r => r != o.Vm.SelectedItem);
        Run();
        Assert.NotSame(first, o.Rec);
        var other = o.Rec.Notes;
        o.Write();
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal(other, o.Rec.Notes);
        Assert.Equal([before + "!"], o.Saved); // on leaving it
        o.Window.Close();
    });

    /// AC7: what fits in the narrow panel, on one line, in both languages.
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en")]
    public Task What_does_not_fit_goes_to_the_menu(string language) => Ui(async () =>
    {
        var o = await OpenAsync("um", language: language);
        o.Rec.NotesPanelWidth = 340;
        Run();
        string[] all = ["NotesStyle", "NotesBold", "NotesItalic", "NotesStrike", "NotesCode", "NotesList", "NotesNumbered", "NotesTasks", "NotesQuote", "NotesLink", "NotesInsertTime", "NotesRule", "NotesFormatMore"];
        string[] Shown() => [.. all.Where(n => o.Tool(n).IsEffectivelyVisible)];
        Assert.Equal(["NotesStyle", "NotesBold", "NotesItalic", "NotesList", "NotesTasks", "NotesInsertTime", "NotesFormatMore"], Shown());
        var last = o.Tool("NotesFormatMore");
        Assert.True(last.TranslatePoint(new Point(last.Bounds.Width, 0), o.Bar)!.Value.X <= o.Bar.Bounds.Width);

        o.Write("um");
        o.Click("NotesFormatMore");
        var quote = o.Bar.moreMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, Tr.Get("notes.format.quote")));
        Assert.True(quote.IsVisible);
        quote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();
        Assert.Equal("> um", o.Rec.Notes);

        o.Rec.NotesExpanded = true;
        Run();
        Assert.Equal(all[..^1], Shown());
        o.Window.Close();
    });

    /// AC8
    [Fact]
    public Task Copying_with_a_selection_takes_only_it() => Ui(async () =>
    {
        var o = await OpenAsync("## Ações\n- **um** e dois\n- três");
        async Task<string> Copied()
        {
            ((MenuFlyout)o.Tool("NotesCopy").Flyout!).Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Run();
            return (await o.Window.Clipboard!.TryGetTextAsync())!.ReplaceLineEndings("\n");
        }

        o.Write("um");
        Assert.Equal("**um**", await Copied());
        o.Editor.Select(3, 3);
        Assert.StartsWith("# recording", await Copied());

        o.Editor.Select(0, o.Rec.Notes.Length);
        Assert.Equal("## Ações\n- **um** e dois\n- três", await Copied());
        o.Window.Close();
    });

    /// AC9
    [Fact]
    public Task The_keyboard_goes_to_the_bar_along_it_and_back() => Ui(async () =>
    {
        var o = await OpenAsync("um dois");
        o.Write("dois");
        o.Press(Key.Tab, RawInputModifiers.Shift);
        Assert.Equal("NotesStyle", o.Focused);
        o.Press(Key.Right);
        o.Press(Key.Right);
        Assert.Equal("NotesItalic", o.Focused);
        o.Press(Key.End);
        Assert.Contains(o.Focused, (string[])["NotesFormatMore", "NotesRule"]);
        o.Press(Key.Right);
        Assert.Equal("NotesStyle", o.Focused);
        o.Press(Key.Right);
        o.Press(Key.Escape);
        Assert.True(o.InTheText);
        Assert.Equal("dois", o.Selected);

        o.Press(Key.Tab, RawInputModifiers.Shift); // back to where it was
        Assert.Equal("NotesBold", o.Focused);
        o.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        o.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Run();
        Assert.Equal("um **dois**", o.Rec.Notes);
        Assert.True(o.InTheText);

        o.Press(Key.Tab); // past the notes
        Assert.False(o.InTheText);
        Assert.Equal(["um **dois**"], o.Saved);
        o.Window.Close();
    });

    [Fact]
    public Task The_styles_show_and_change_what_is_selected() => Ui(async () =>
    {
        var o = await OpenAsync("# um\n\ndois");
        o.Write();
        Assert.Equal("Texto", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        o.Editor.Select(3, 3);
        Run();
        Assert.Equal("Título", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        Assert.False(o.Tool("NotesBold").IsEnabled); // it is bold already
        var folded = o.Vm.SidebarCollapsed;
        o.Press(Key.B, RawInputModifiers.Control);
        Assert.Equal((folded, "# um\n\ndois"), (o.Vm.SidebarCollapsed, o.Rec.Notes));

        o.Press(Key.A, RawInputModifiers.Control);
        Assert.Equal("Misto", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        o.Click("NotesStyle");
        o.Bar.styleMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Subtítulo")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        o.Bar.styleMenu.Hide(); // as a click does
        Run();
        Assert.Equal("## um\n\n## dois", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control); // one thing to undo
        Assert.Equal("# um\n\ndois", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task The_link_is_written_changed_and_removed() => Ui(async () =>
    {
        var o = await OpenAsync("ver o **site** novo");
        o.Write("site");
        TextBox Box(string name) => ((Control)o.Bar.linkBox.Content!).GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
        void Do(string name) { ((Control)o.Bar.linkBox.Content!).GetVisualDescendants().OfType<Button>().Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Run(); }

        o.Click("NotesLink");
        Assert.Equal("site", Box("NotesLinkText").Text);
        Assert.True(Box("NotesLinkAddress").IsFocused);
        Box("NotesLinkAddress").Text = "javascript:alert(1)";
        Do("NotesLinkApply");
        Assert.Equal("ver o **site** novo", o.Rec.Notes);
        Box("NotesLinkAddress").Text = "exemplo.com";
        Do("NotesLinkApply");
        Assert.Contains("](https://exemplo.com)", o.Rec.Notes);
        Assert.Contains("site", o.Rec.Notes);
        Assert.True(o.InTheText);

        var at = o.Rec.Notes.IndexOf("site", StringComparison.Ordinal) + 1;
        o.Editor.Select(at, at);
        Run();
        o.Press(Key.K, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("https://exemplo.com", Box("NotesLinkAddress").Text);
        Box("NotesLinkText").Text = "portal";
        Box("NotesLinkAddress").Text = "ana@exemplo.com";
        Do("NotesLinkApply");
        Assert.Contains("[portal](mailto:ana@exemplo.com)", o.Rec.Notes);

        at = o.Rec.Notes.IndexOf("portal", StringComparison.Ordinal) + 1;
        o.Editor.Select(at, at);
        Run();
        o.Click("NotesLink");
        Do("NotesLinkRemove");
        Assert.DoesNotContain("](", o.Rec.Notes);
        Assert.Contains("portal", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task Times_play_and_addresses_open_only_when_they_are_safe() => Ui(async () =>
    {
        var o = await OpenAsync("preço (00:53) em https://a.b e [x](file:///c:/x) [y](mailto:a@b.c)", audio: true);
        o.Write();
        var opened = new List<string>();
        o.Editor.OpenLink = uri => { opened.Add(uri.ToString()); return Task.FromResult(true); };

        o.ClickAt(o.Window.PointAt(o.Rec.Notes.IndexOf("0:53", StringComparison.Ordinal)));
        Assert.Equal(53, o.Player.Position);
        o.ClickAt(o.Window.PointAt(o.Rec.Notes.IndexOf("ttps", StringComparison.Ordinal)));
        o.ClickAt(o.Window.PointAt(o.Rec.Notes.IndexOf("x](", StringComparison.Ordinal)));
        o.ClickAt(o.Window.PointAt(o.Rec.Notes.IndexOf("y](", StringComparison.Ordinal)));
        Assert.Equal(["https://a.b/", "mailto:a@b.c"], opened);
        o.Window.Close();
    });

    [Fact]
    public Task The_time_goes_where_the_caret_is_and_over_nothing() => Ui(async () =>
    {
        var o = await OpenAsync("- [ ] um dois", audio: true);
        o.Rec.Player.PlayFrom(125);
        o.Write("um");
        o.Click("NotesInsertTime");
        Assert.Equal("- [ ] um [02:05]  dois", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("- [ ] um dois", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task In_empty_notes_the_bar_works_and_an_undo_with_nothing_to_undo_does_nothing() => Ui(async () =>
    {
        var o = await OpenAsync("");
        o.Press(Key.Z, RawInputModifiers.Control);
        o.Click("NotesTasks");
        Assert.True(o.InTheText);
        o.Type("pão");
        Assert.Equal("- [ ] pão", o.Rec.Notes);
        o.Press(Key.Enter);
        o.Type("leite");
        Assert.Equal("- [ ] pão\n- [ ] leite", o.Rec.Notes);
        o.Window.Close();
    });

    /// The panel's own buttons and menus, and another window, are not leaving the notes.
    [Fact]
    public Task Only_leaving_for_another_part_of_the_window_saves() => Ui(async () =>
    {
        var o = await OpenAsync("um");
        o.Write();
        o.Type("!");
        var copy = o.Tool("NotesCopy");
        copy.Focus();
        copy.Flyout!.ShowAt(copy);
        Run();
        copy.Flyout.Hide();
        Run();
        o.Click("NotesExpand");
        Assert.True(o.Rec.NotesExpanded);
        o.Click("NotesExpand");
        Assert.Empty(o.Saved);

        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus();
        Run();
        Assert.Equal(["um!"], o.Saved);
        o.Window.Close();
    });

    /// The text of the editor takes the app's colors, whatever the theme.
    [Theory]
    [InlineData(ThemeChoice.Dracula, "pt-BR")]
    [InlineData(ThemeChoice.Hero, "en")]
    public Task The_editor_has_the_colors_of_the_theme(ThemeChoice theme, string language) => Ui(async () =>
    {
        Themes.Apply(theme);
        try
        {
            var o = await OpenAsync("""
                # Metas da sprint 42
                - Checkout mobile para **10% dos usuários**
                - P95 do catálogo *abaixo* de ~~300~~ `200 ms`

                ## Ações
                - [ ] Bruno: terminar novas tentativas (cartões vencidos)
                - [x] Carla: compartilhar protótipo do checkout
                1. primeiro
                2. segundo

                > O checkout sai nesta sprint.

                Base: 31% de abandono no pagamento (00:53)
                Ver [o painel](https://exemplo.com) e https://exemplo.com/a

                ---

                ── Resumo · Claude Code · 2026-12-08 11:40 ──
                Falta tratar os cartões que vencem no meio de uma tentativa (00:12).
                """.ReplaceLineEndings("\n"), audio: true, language: language);
            o.Rec.NotesPanelWidth = 460;
            Run();
            Screenshot(o.Window, $"notes-read-{theme}");
            o.Write("Checkout");
            var view = o.Editor.GetVisualDescendants().OfType<RenderedEditorView>().Single();
            object? Token(string key) => o.Window.TryFindResource(key, o.Window.ActualThemeVariant, out var brush) ? brush : null;
            Assert.Equal([Token("Text"), Token("Accent"), Token("Selection"), Token("TextFaint")], [view.Foreground, view.LinkForeground, view.SelectionBrush, view.FaintForeground]);
            Screenshot(o.Window, $"notes-write-{theme}");
            o.Rec.NotesPanelWidth = 340;
            Run();
            o.Click("NotesFormatMore");
            Screenshot(o.Window, $"notes-narrow-more-{theme}");
            o.Bar.moreMenu.Hide();
            Run();
            o.Click("NotesLink");
            Screenshot(o.Window, $"notes-link-{theme}");
            o.Bar.linkBox.Hide();
            Run();
            o.Rec.NotesExpanded = true;
            Run();
            o.Click("NotesStyle");
            Screenshot(o.Window, $"notes-expanded-style-{theme}");
            o.Window.Close();
        }
        finally
        {
            Themes.Apply(ThemeChoice.Dracula);
        }
    });

    static void Screenshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is not { } dir) return;
        Run();
        var shot = window.CaptureRenderedFrame();
        Assert.NotNull(shot);
#pragma warning disable CS0618 // the encoder-options overload adds nothing for a test screenshot
        shot.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
    }

    /// Long notes: a click puts the caret there and scrolls nothing.
    [Fact]
    public Task The_line_clicked_stays_where_it_was() => Ui(async () =>
    {
        var o = await OpenAsync(string.Join("\n\n", Enumerable.Range(1, 80).Select(i => $"## Título {i}\nlinha {i} do texto")));
        await SettleAsync();
        var scroll = o.Editor.Scroll();
        scroll.Offset = new Vector(0, scroll.Extent.Height / 2);
        Run();
        var place = scroll.Offset;

        o.ClickAt(o.Window.PointAt("linha 45 do"));

        Assert.True(o.InTheText);
        Assert.Equal(o.Rec.Notes.IndexOf("linha 45 do", StringComparison.Ordinal), o.Editor.SelectionStart);
        Assert.Equal(place, scroll.Offset);
        o.Window.Close();
    });
}
