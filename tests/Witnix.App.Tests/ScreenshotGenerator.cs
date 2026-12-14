using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

// changes the app-wide theme and language: never alongside the other window tests
[CollectionDefinition(nameof(ScreenshotCollection), DisableParallelization = true)]
public sealed class ScreenshotCollection;

/// The screenshots in docs/screenshots, made from the real windows with a fictional library.
/// Skipped unless WITNIX_DOCS_SCREENSHOTS names the folder to write them to.
[Collection(nameof(ScreenshotCollection))]
public sealed class ScreenshotGenerator : IDisposable
{
    const string Variable = "WITNIX_DOCS_SCREENSHOTS";
    const int Width = 1440, Height = 900;
    // a made-up conferencing app: the prompt names whichever app released the microphone
    const string MeetingApp = "ConfCall";

    static string? OutDir => Environment.GetEnvironmentVariable(Variable);
    public static bool Enabled => !string.IsNullOrWhiteSpace(OutDir);

    readonly List<string> temp = [];

    public void Dispose()
    {
        foreach (var dir in temp)
            try { Directory.Delete(dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a file still open: the temp folder keeps it */ }
    }

    string NewTemp(string prefix)
    {
        var dir = Directory.CreateTempSubdirectory(prefix).FullName;
        temp.Add(dir);
        return dir;
    }

    [Fact(Skip = "Set " + Variable + "=<folder> to write the docs screenshots", SkipUnless = nameof(Enabled))]
    public Task Writes_the_docs_screenshots() => UiSession.Instance.Dispatch(async () =>
    {
        Directory.CreateDirectory(OutDir!);
        try
        {
            await MainWindowShotsAsync("en", "");
            await MainWindowShotsAsync("pt-BR", "-pt-BR");
            await SettingsShotsAsync("en", "");
            await SettingsShotsAsync("pt-BR", "-pt-BR");
        }
        finally
        {
            Themes.Apply(ThemeChoice.Dracula);
            Tr.Instance.Use("pt-BR");
        }
        return true;
    }, TestContext.Current.CancellationToken);

    async Task MainWindowShotsAsync(string language, string suffix)
    {
        var english = language == "en";
        Tr.Instance.Use(language);
        Themes.Apply(ThemeChoice.Dracula);
        var root = NewTemp("witnix-shots-");
        ScreenshotData.Write(root, language);
        var host = new FakeHost(root)
        {
            Self = ScreenshotData.Me,
            Devices = new([new("mic1", english ? "Headset Microphone" : "Microfone do headset", true)],
                [new("out1", english ? "Speakers" : "Alto-falantes", true)]),
        };
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = Width, Height = Height };
        window.Show();
        await SettleAsync(() => vm.Selected is not { Player: { HasAudio: true, Peaks: null } });

        await SaveAsync(window, "main-dark" + suffix);
        if (!english)
        {
            window.Close();
            return;
        }

        // by folder, the tree opened down to the meeting on screen
        await vm.SetViewAsync(true);
        await SettleAsync();
        // one at a time: opening a folder is what puts the ones inside it among the rows
        while (vm.TreeRows.OfType<FolderRow>().FirstOrDefault(f => f.IsCollapsed) is { } closed) vm.ToggleFolderCommand.Execute(closed);
        await vm.SaveFoldersSplitAsync(0.8); // room for the whole tree, no row cut
        await SettleAsync();
        await SaveAsync(window, "folders");
        await vm.SetViewAsync(false);
        await SettleAsync();

        Themes.Apply(ThemeChoice.Hero);
        await SettleAsync();
        await SaveAsync(window, "main-light");
        Themes.Apply(ThemeChoice.Dracula);
        await SettleAsync();

        vm.SearchText = "pricing";
        await vm.SearchCommand.ExecuteAsync(null);
        await SettleAsync();
        await SaveAsync(window, "search");
        vm.ClearSearchCommand.Execute(null);

        // a meeting being recorded: levels moving, live transcription not yet asked for
        var started = DateTime.Now.AddMinutes(-23).AddSeconds(-41);
        var live = ScreenshotData.StartLive(root, started, "Product sync");
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = live, RecordingStartedUtc = started.ToUniversalTime() });
        Dispatcher.UIThread.RunJobs();
        // speech-like levels: someone talks on the mic, then others through the system audio
        var random = new Random(7);
        double level = 0.3;
        for (var i = 0; i < 600; i++)
        {
            var target = random.NextDouble() < 0.08 ? 0.02 : 0.15 + 0.6 * random.NextDouble();
            level += (target - level) * 0.45;
            var mine = i % 160 < 90;
            host.RaiseLevels(new LevelUpdate((float)(mine ? level : level * 0.1), (float)(mine ? level * 0.1 : level)));
        }
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        await SettleAsync();
        await SaveAsync(window, "recording-live");

        // the same with live transcription on, turned on 22 minutes in
        const double Into = 22 * 60;
        host.Raise(host.State with { LiveTranscribing = true });
        host.RaiseLive(new LiveUpdate(live, 0,
        [
            new TranscriptSegment(Into + 2.0, Into + 6.5, "Okay, I think everyone's here. Let's do a quick round of updates."),
            new TranscriptSegment(Into + 7.0, Into + 13.8, "On my side, the onboarding emails are drafted. I'd love a second pair of eyes before Friday."),
            new TranscriptSegment(Into + 14.2, Into + 19.0, "I can review them this afternoon."),
            new TranscriptSegment(Into + 19.6, Into + 27.4, "Great. The other thing is the search feature: support logged twelve requests for it this week alone."),
            new TranscriptSegment(Into + 28.0, Into + 33.5, "Then let's move it to the top of the roadmap and scope it on Thursday."),
        ]));
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        await SettleAsync();
        await SaveAsync(window, "recording-live-text");

        // the conferencing app let go of the microphone: the "did the meeting end?" prompt
        var prompt = new MeetingEndWindow { DataContext = vm };
        host.Raise(host.State with { MeetingEnd = new MeetingEndPrompt([MeetingApp], DateTime.UtcNow.AddSeconds(44.5)) });
        prompt.Show();
        await SettleAsync();
        await SaveAsync(prompt, "meeting-end");
        prompt.Close();
        host.Raise(host.State with { MeetingEnd = null });
        Dispatcher.UIThread.RunJobs();
        window.Close();
    }

    async Task SettingsShotsAsync(string language, string suffix)
    {
        Tr.Instance.Use(language);
        Themes.Apply(ThemeChoice.Dracula);
        // AI tools found in an empty, temporary profile: two of them already have Witnix
        var home = NewTemp("witnix-home-");
        var appData = Path.Combine(home, "AppData");
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        Directory.CreateDirectory(Path.Combine(appData, "Claude"));
        Directory.CreateDirectory(Path.Combine(appData, "Code", "User"));
        File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
        var mcp = new McpIntegrationViewModel(Witnix.Core.Integrations.McpClient.All(home, appData), typeof(ScreenshotGenerator).Assembly.Location);
        foreach (var name in new[] { "Claude Code", "Claude Desktop" }) mcp.Clients.Single(c => c.Name == name).ActCommand.Execute(null);
        mcp.Message = "";

        var store = new FakeSettingsStore { Current = new AppSettings { Ui = { Theme = ThemeChoice.Dracula, Language = language }, Transcription = { Device = ComputeDevice.Nvidia } } };
        store.Profiles.Clear();
        store.Profiles.AddRange([new("Ana Souza", 12), new("Bruno Lima", 8), new("Carla Mendes", 5), new("Diego Rocha", 3)]);
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, mcp, store, "1.0.0");
        var window = new SettingsWindow(vm) { Height = 860 }; // tall enough for the whole AI page, no scrollbar
        window.Show();

        foreach (var (key, name) in new[] { ("ai", "settings-mcp"), ("transcription", "settings-transcription"), ("appearance", "settings-appearance") })
        {
            if (suffix.Length > 0 && key != "ai") continue;
            vm.Category = vm.Categories.Single(c => c.Key == key);
            await SettleAsync();
            await SaveAsync(window, name + suffix);
        }
        window.Close();
    }

    /// Lets layout, bindings, background work and entrance animations finish.
    static async Task SettleAsync(Func<bool>? ready = null)
    {
        for (var i = 0; i < 300 && ready?.Invoke() == false; i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
        for (var i = 0; i < 25; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    /// The frame as shown, then the same window drawn at twice the size for high-DPI screens.
    /// The headless window always renders at scale 1, and RenderTargetBitmap at 192 dpi drops
    /// the content of buttons with a shadow, so the 2x frame is the window's content scaled up
    /// in a window twice as large.
    static async Task SaveAsync(Window window, string name)
    {
        Capture(window, name);
        var size = window.ClientSize;
        var content = (Control)window.Content!;
        window.Content = null;
        window.Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(2, 2), Child = content };
        window.Width = size.Width * 2;
        if (window.SizeToContent != SizeToContent.Height) window.Height = size.Height * 2;
        await SettleAsync();
        Capture(window, name + "@2x");
        ((LayoutTransformControl)window.Content).Child = null;
        content.RenderTransform = null; // left behind by the LayoutTransformControl
        window.Content = content;
        window.Width = size.Width;
        if (window.SizeToContent != SizeToContent.Height) window.Height = size.Height;
        await SettleAsync();
    }

    static void Capture(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var shot = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame for " + name);
#pragma warning disable CS0618 // the encoder-options overload adds nothing for a screenshot
        shot.Save(Path.Combine(OutDir!, name + ".png"));
#pragma warning restore CS0618
    }
}
