using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The small bar with the recording's controls, shown while the main window is out of sight.
public class FloatingBarTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-bar-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    sealed record Scene(MainWindow Window, MainViewModel Vm, FakeHost Host, FloatingBarController Bar);

    static void Run() => Dispatcher.UIThread.RunJobs();

    async Task<Scene> OpenAsync(Action<AppSettings>? settings = null)
    {
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        settings?.Invoke(host.Settings);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm);
        var bar = new FloatingBarController(window, vm);
        window.Show();
        Run();
        return new(window, vm, host, bar);
    }

    static readonly DateTime Now = new(2026, 12, 22, 13, 0, 0, DateTimeKind.Utc);

    void Record(Scene s, string name = "recording_20261222_100000")
    {
        s.Vm.UtcNow = () => Now;
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 22, 10, 0, 0)));
        s.Host.Raise(s.Host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory, RecordingStartedUtc = Now.AddSeconds(-75) });
        Run();
    }

    static void Stop(Scene s)
    {
        s.Host.Raise(s.Host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null, PausedAtUtc = null });
        Run();
    }

    static void Minimize(Scene s)
    {
        s.Window.WindowState = WindowState.Minimized;
        Run();
    }

    static Button Button(Scene s, string name) => s.Bar.Bar!.FindControl<Button>(name)!;

    static void Click(Scene s, string name)
    {
        var button = Button(s, name);
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Run();
    }

    static IEnumerable<string> Texts(Scene s) => s.Bar.Bar!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");

    [Fact]
    public Task It_shows_while_recording_with_the_window_minimized_or_in_the_tray() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Assert.Null(s.Bar.Bar); // nothing being recorded
        Record(s);
        Assert.True(s.Bar.Bar is { IsVisible: true });
        s.Window.ShowFromTray();
        Run();
        Assert.Null(s.Bar.Bar);
        s.Window.Hide();
        Run();
        Assert.True(s.Bar.Bar is { IsVisible: true });
        var shown = s.Bar.Bar!;
        Stop(s);
        Assert.Null(s.Bar.Bar);
        Assert.False(shown.IsVisible);
    });

    [Fact]
    public Task It_is_on_top_and_takes_neither_the_focus_nor_the_taskbar() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        Assert.True(bar.Topmost);
        Assert.False(bar.ShowActivated);
        Assert.False(bar.ShowInTaskbar);
        Assert.False(bar.IsActive);
    });

    [Fact]
    public Task The_setting_turns_it_off_at_once() => Ui(async () =>
    {
        var s = await OpenAsync(a => a.Ui.FloatingBar = false);
        Minimize(s);
        Record(s);
        Assert.Null(s.Bar.Bar);
        var on = s.Host.Settings.Clone();
        on.Ui.FloatingBar = true;
        await s.Vm.SaveSettingsAsync(on);
        Run();
        Assert.NotNull(s.Bar.Bar);
        var off = on.Clone();
        off.Ui.FloatingBar = false;
        await s.Vm.SaveSettingsAsync(off);
        Run();
        Assert.Null(s.Bar.Bar);
    });

    [Fact]
    public Task It_waits_for_the_recording_started_notice_to_close() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Window? notice = null;
        s.Vm.AutoRecordingStarted += (_, _) =>
        {
            notice = new AutoRecordWindow("x", null, null);
            notice.Show();
            s.Bar.Notice(notice);
        };
        s.Host.State = s.Host.State with { AutoStartedBy = "Microsoft Teams" };
        Record(s);
        Assert.NotNull(notice);
        Assert.Null(s.Bar.Bar);
        notice.Close();
        Run();
        Assert.NotNull(s.Bar.Bar);
    });

    [Fact]
    public Task Hiding_it_lasts_for_this_recording_and_the_tray_brings_it_back() => Ui(async () =>
    {
        var s = await OpenAsync();
        var changes = 0;
        s.Bar.Changed += () => changes++;
        Minimize(s);
        Record(s);
        Assert.False(s.Bar.CanShowAgain);
        Click(s, "HideButton");
        Assert.Null(s.Bar.Bar);
        Assert.True(s.Bar.CanShowAgain);
        Assert.True(changes > 0);
        Assert.DoesNotContain("stop", s.Host.Calls); // the recording goes on
        s.Bar.ShowAgain();
        Run();
        Assert.NotNull(s.Bar.Bar);
        Assert.False(s.Bar.CanShowAgain);

        Click(s, "HideButton");
        Stop(s);
        Assert.False(s.Bar.CanShowAgain);
        Record(s, "recording_20261222_110000");
        Assert.NotNull(s.Bar.Bar);
    });

    [Fact]
    public Task It_pauses_resumes_stops_and_opens_Witnix() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        s.Vm.Tick();
        Run();
        Assert.Contains("01:15", Texts(s));
        Assert.DoesNotContain("Pausada", Texts(s));
        Assert.True(Button(s, "PauseButton").IsVisible);
        Assert.False(Button(s, "ResumeButton").IsVisible);
        Click(s, "PauseButton");
        Assert.Equal("pause True", s.Host.Calls[^1]);

        s.Host.Raise(s.Host.State with { PausedAtUtc = DateTime.UtcNow });
        Run();
        Assert.Contains("Pausada", Texts(s));
        Assert.False(Button(s, "PauseButton").IsVisible);
        Assert.True(Button(s, "ResumeButton").IsVisible);
        Click(s, "ResumeButton");
        Assert.Equal("pause False", s.Host.Calls[^1]);

        Click(s, "StopButton");
        Assert.Equal("stop", s.Host.Calls[^1]);
        Assert.False(s.Window.IsActive && s.Window.WindowState == WindowState.Normal);

        Click(s, "OpenButton");
        Assert.Equal(WindowState.Normal, s.Window.WindowState);
        Assert.Null(s.Bar.Bar);
    });

    [Fact]
    public Task No_sound_from_the_microphone_or_the_system_is_flagged() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        bool Alert(string name) => s.Bar.Bar!.FindControl<Control>(name)!.IsEffectivelyVisible;
        Assert.False(Alert("MicAlert"));
        Assert.False(Alert("SystemAlert"));
        s.Host.Raise(s.Host.State with { MicStalled = true, SystemAudioSilent = true });
        Run();
        Assert.True(Alert("MicAlert"));
        Assert.True(Alert("SystemAlert"));
        var name = AutomationProperties.GetName(s.Bar.Bar!.FindControl<Control>("MicAlert")!);
        Assert.Equal(Tr.Get("warning.mic_stalled"), name);

        s.Host.Raise(s.Host.State with { MicStalled = false, SystemAudioSilent = false, SystemStalled = true });
        Run();
        Assert.True(Alert("SystemAlert"));
        Assert.Equal(Tr.Get("warning.system_stalled"), AutomationProperties.GetName(s.Bar.Bar!.FindControl<Control>("SystemAlert")!));
        Assert.Equal(Tr.Get("warning.system_stalled"), s.Vm.Warning);

        s.Host.Raise(s.Host.State with { DiskWrite = DiskWrite.Retrying });
        Run();
        Assert.Equal(Tr.Get("warning.disk_retrying"), s.Vm.Warning);
        s.Host.Raise(s.Host.State with { DiskWrite = DiskWrite.Lost });
        Run();
        Assert.Equal(Tr.Get("warning.disk_lost"), s.Vm.Warning);
        s.Host.Raise(s.Host.State with { DiskWrite = DiskWrite.Ok });

        s.Host.Raise(s.Host.State with { MicStalled = false, SystemAudioSilent = false, SystemStalled = false });
        Run();
        s.Vm.MicMuted = true; // muted in the main window: nothing is heard either
        Run();
        Assert.True(Alert("MicAlert"));
        Assert.False(Alert("SystemAlert"));
        Assert.Equal(Tr.Get("bar.mic.muted"), AutomationProperties.GetName(s.Bar.Bar!.FindControl<Control>("MicAlert")!));
    });

    [Fact]
    public Task A_voice_the_meeting_withholds_shows_the_button_muted_and_says_why() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        foreach (var (why, key) in new[] { (VoiceOff.MutedInMeeting, "warning.voice_muted_in_meeting"), (VoiceOff.NoMeetingMicrophone, "warning.voice_no_meeting_mic") })
        {
            s.Host.Raise(s.Host.State with { VoiceOff = why });
            Run();
            Assert.True(s.Vm.MicMuted);
            Assert.Equal(Tr.Get(key), s.Vm.Warning);
            Assert.Equal(Tr.Get(key), AutomationProperties.GetName(s.Bar.Bar!.FindControl<Control>("MicAlert")!));
        }
        Assert.DoesNotContain(s.Host.Calls, c => c.StartsWith("mute", StringComparison.Ordinal));

        s.Vm.MicMuted = false; // the button turns the voice on
        Assert.Equal("mute False", s.Host.Calls[^1]);
        s.Host.Raise(s.Host.State with { VoiceOff = VoiceOff.None });
        Run();
        Assert.False(s.Vm.MicMuted);
        Assert.Null(s.Vm.Warning);
    });

    [Fact]
    public Task The_microphone_is_muted_only_when_the_Host_says_so() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        s.Vm.MicMuted = true;
        Assert.Equal("mute True", s.Host.Calls[^1]);
        s.Host.Raise(s.Host.State with { MicMuted = true });
        Stop(s);
        s.Host.State = s.Host.State with { MicMuted = false };
        Record(s, "recording_20261222_110000");
        Assert.False(s.Vm.MicMuted);
        Assert.False(s.Vm.MicAlert);

        s.Host.Calls.Clear();
        s.Host.Raise(s.Host.State with { MicMuted = true }); // muted from the start by the settings
        Run();
        Assert.True(s.Vm.MicMuted);
        Assert.True(s.Bar.Bar!.FindControl<Control>("MicAlert")!.IsEffectivelyVisible);
        Assert.DoesNotContain(s.Host.Calls, c => c.StartsWith("mute", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(-1)] // the meeting's window, which falls back to what is on screen
    [InlineData(0)] // a whole screen
    public Task The_bar_is_off_the_screen_while_the_picture_is_taken(int screen) => Ui(async () =>
    {
        var s = await OpenAsync(a => a.Ui.ScreenshotScreen = screen);
        s.Host.MeetingWindow = 5;
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        var visible = bar.IsVisible;
        bar.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty) visible = bar.IsVisible;
        };
        bool? during = null;
        s.Vm.ScreenBounds = _ => (0, 0, 2, 2);
        s.Vm.Capture = (_, _) =>
        {
            during = visible;
            return new Native.ScreenCapture.Shot(2, 2, new byte[16]);
        };
        await s.Vm.ScreenshotAsync();
        Run();
        Assert.False(during);
        Assert.True(bar.IsVisible);
        Assert.True(s.Vm.ScreenshotSaved);
        Assert.True(bar.FindControl<IconView>("ShotDone")!.IsVisible);
        Assert.False(bar.FindControl<IconView>("ShotFailed")!.IsVisible);
        Assert.StartsWith("add notes ![](screenshots/", s.Host.Calls[^1]);
    });

    [Fact]
    public Task A_bar_opened_during_a_picture_waits_for_it() => Ui(async () =>
    {
        var s = await OpenAsync();
        Record(s);
        var restore = await s.Vm.ClearScreen!();
        Minimize(s);
        Assert.False(s.Bar.Bar!.IsVisible);
        restore();
        Run();
        Assert.True(s.Bar.Bar!.IsVisible);
    });

    [Fact]
    public Task A_click_that_does_not_move_it_saves_no_position() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        var grip = new Point(12, bar.Bounds.Height / 2);
        bar.MouseDown(grip, MouseButton.Left, RawInputModifiers.None);
        bar.MouseUp(grip, MouseButton.Left, RawInputModifiers.None);
        Run();
        Assert.Null(s.Host.Settings.Ui.FloatingBarX);
    });

    [Fact]
    public Task A_click_that_slips_a_pixel_is_not_a_drag() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        var from = bar.Position;
        var grip = new Point(12, bar.Bounds.Height / 2);
        bar.MouseDown(grip, MouseButton.Left, RawInputModifiers.None);
        bar.MouseMove(grip + new Point(1, 1), RawInputModifiers.LeftMouseButton);
        bar.MouseUp(grip + new Point(1, 1), MouseButton.Left, RawInputModifiers.None);
        Run();
        Assert.Equal(from, bar.Position);
        Assert.Null(s.Host.Settings.Ui.FloatingBarX);
    });

    [Fact]
    public Task Dropped_past_the_edge_it_is_pushed_back_at_once() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        var area = bar.Screens.Primary!.WorkingArea;
        var grip = new Point(12, bar.Bounds.Height / 2);
        bar.MouseDown(grip, MouseButton.Left, RawInputModifiers.None);
        bar.MouseMove(grip + new Point(area.Width, 0), RawInputModifiers.LeftMouseButton);
        bar.MouseUp(grip + new Point(area.Width, 0), MouseButton.Left, RawInputModifiers.None);
        Run();
        Assert.True(bar.Position.X + bar.Bounds.Width <= area.Right, $"{bar.Position.X} + {bar.Bounds.Width} > {area.Right}");
    });

    [Fact]
    public Task Every_button_has_a_tip_and_a_name_and_hiding_is_not_an_X() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is { } shots)
        {
            s.Host.Raise(s.Host.State with { PausedAtUtc = DateTime.UtcNow, MicStalled = true });
            Run();
            using var frame = s.Bar.Bar!.CaptureRenderedFrame()!;
#pragma warning disable CS0618 // as in MainWindowTests
            frame.Save(Path.Combine(shots, "floating-bar.png"));
#pragma warning restore CS0618
        }
        var buttons = s.Bar.Bar!.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(6, buttons.Count);
        foreach (var b in buttons)
        {
            var tip = Assert.IsType<string>(ToolTip.GetTip(b));
            Assert.False(string.IsNullOrWhiteSpace(tip) || tip.StartsWith("bar.", StringComparison.Ordinal), b.Name);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)), b.Name);
        }
        Assert.Equal("Ocultar (a gravação continua)", ToolTip.GetTip(Button(s, "HideButton")));
        var icon = Button(s, "HideButton").GetVisualDescendants().OfType<IconView>().Single().Data;
        Assert.Same(Theming.Themes.Icon("eye-off"), icon);
    });

    [Fact]
    public Task A_screenshot_that_fails_brings_the_bar_back_and_says_so() => Ui(async () =>
    {
        var s = await OpenAsync(a => a.Ui.ScreenshotScreen = 0);
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        bool Shown(string name) => bar.FindControl<IconView>(name)!.IsVisible;

        var restore = await s.Vm.ClearScreen!();
        Assert.False(bar.IsVisible);
        s.Host.Raise(s.Host.State with { PausedAtUtc = DateTime.UtcNow }); // news meanwhile
        Run();
        Assert.False(bar.IsVisible);
        restore();
        Run();
        Assert.True(bar.IsVisible);

        // a whole screen is what would have the bar in it: it is asked to leave for that shot
        var cleared = 0;
        var restored = 0;
        s.Vm.ClearScreen = () =>
        {
            cleared++;
            return Task.FromResult<Action>(() => restored++);
        };
        s.Vm.ScreenBounds = _ => null; // no real picture of the desktop in a test
        await s.Vm.ScreenshotAsync();
        Assert.Equal((1, 1), (cleared, restored));
        Assert.False(s.Vm.ScreenshotSaved);
        Run();
        Assert.True(Shown("ShotFailed"));
        Assert.False(Shown("ShotDone"));

    });

    [Fact]
    public Task It_is_dragged_and_comes_back_where_it_was_left() => Ui(async () =>
    {
        var s = await OpenAsync();
        Minimize(s);
        Record(s);
        var bar = s.Bar.Bar!;
        var from = bar.Position;
        var grip = new Point(12, bar.Bounds.Height / 2);
        bar.MouseDown(grip, MouseButton.Left, RawInputModifiers.None);
        bar.MouseMove(grip + new Point(-300, -200), RawInputModifiers.LeftMouseButton);
        bar.MouseUp(grip + new Point(-300, -200), MouseButton.Left, RawInputModifiers.None);
        Run();
        var left = bar.Position;
        Assert.NotEqual(from, left);
        Assert.Equal((left.X, left.Y), (s.Host.Settings.Ui.FloatingBarX, s.Host.Settings.Ui.FloatingBarY));

        s.Window.ShowFromTray();
        Run();
        Minimize(s);
        Assert.Equal(left, s.Bar.Bar!.Position);
    });

    [Fact]
    public Task Settings_have_it_in_a_block_of_its_own_under_Recordings() => Ui(async () =>
    {
        Tr.Instance.Use("pt-BR");
        var settings = new SettingsViewModel(new AppSettings(), hasToken: true);
        Assert.True(settings.FloatingBar);
        var window = new SettingsWindow(settings);
        window.Show();
        Run();
        var box = window.FindControl<CheckBox>("FloatingBarBox")!;
        Assert.Equal("Mostrar a barra flutuante ao gravar com o app minimizado", Avalonia.Automation.AutomationProperties.GetName(box));
        var page = Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(box).OfType<StackPanel>().First(p => p.Classes.Contains("page"));
        Assert.Equal("recordings", page.Tag);
        var block = Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(box).OfType<Border>().First(b => b.Classes.Contains("setting"));
        Assert.Single(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(block).OfType<CheckBox>());

        box.IsChecked = false;
        Assert.False(settings.Result().Ui.FloatingBar);
        Assert.False(new SettingsViewModel(settings.Result(), hasToken: true).FloatingBar);
        window.Close();
        await Task.CompletedTask;
    });
}
