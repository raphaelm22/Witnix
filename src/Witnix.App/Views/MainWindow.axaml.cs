using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

public sealed partial class MainWindow : Window
{
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    // the playhead and the highlighted line follow the audio
    readonly DispatcherTimer playback = new() { Interval = TimeSpan.FromMilliseconds(100) };
    // the view models hold the link; the supervisor puts a connection behind it
    internal readonly HostLink link = new();
    internal HostSupervisor? supervisor;

    /// How long quitting waits (tests take it over).
    internal Func<TimeSpan, Task> QuitDelay { get; set; } = Task.Delay;
    PlayerAdapter? player;
    // made when connecting: Velopack needs the app's startup hook, which tests do not run
    Updates? updates;

    internal MainViewModel? Vm => DataContext as MainViewModel;

    /// The real window: connects to the Host (starting it when needed).
    public MainWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            // macOS draws its own three buttons, at the left; the top bar starts after them
            WindowDecorations = Avalonia.Controls.WindowDecorations.Full;
            CaptionButtons.IsVisible = false;
            TopColumns.Margin = new Avalonia.Thickness(12, 0, 12, 0);
#if MACOS
            MacMenu.ForWindow(this);
            // before the window is first seen, so that the buttons do not jump
            if (TryGetPlatformHandle()?.Handle is { } handle and not 0) Native.TitleBar.Unify(handle);
#endif
            ClearMacButtons();
        }
        TopSearch.SizeChanged += (_, e) => FitSearch(e.NewSize.Width);
        // opened normal, CenterScreen has placed it; from then on it stays where the user puts it
        Opened += (_, _) => placed = WindowState == WindowState.Normal;
        Opened += async (_, _) => await ConnectAsync();
        // restored from the Recycle Bin meanwhile?
        Activated += async (_, _) => await (Vm?.ReloadIfFoldersChangedAsync() ?? Task.CompletedTask);
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            clock.Stop();
            playback.Stop();
            player?.Dispose();
            supervisor?.Dispose();
        };
        clock.Tick += (_, _) => Vm?.Tick();
        clock.Start();
        playback.Tick += (_, _) => Vm?.Selected?.Player.Tick();
        playback.Start();
        WatchSidebar();
    }

    /// The sidebar's width follows its edge, and the top bar and the loading skeleton keep in
    /// line with it (the search box starts where the main column does).
    void WatchSidebar()
    {
        SidebarColumn.PropertyChanged += (_, e) =>
        {
            if (e.Property == ColumnDefinition.WidthProperty) AlignToSidebar();
        };
        // the release of a double click ends a "drag" too, and a plain click is none: neither may
        // keep the width on screen, which in a small window is less than the one chosen
        var reset = false;
        var from = 0.0; // the event's vector is not zero in a click that moved nothing
        SidebarEdge.DragStarted += (_, _) => (reset, from) = (false, SidebarColumn.Width.Value);
        SidebarEdge.DragCompleted += async (_, _) =>
        {
            if (!reset && Math.Abs(SidebarColumn.Width.Value - from) >= 1 && Vm is { } vm) await vm.SaveSidebarWidthAsync(SidebarColumn.ActualWidth);
        };
        SidebarEdge.DoubleTapped += (_, _) =>
        {
            reset = true;
            ResetSidebarWidth();
        };
        // the keyboard does what the pointer does, like the sidebar's other dividers
        SidebarEdge.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter) ResetSidebarWidth();
            else if (e.Key is Key.Left or Key.Right)
            {
                // at the limit nothing moves, and a wider width chosen before is not overwritten
                var to = Math.Clamp(SidebarColumn.ActualWidth + (e.Key == Key.Right ? SidebarStep : -SidebarStep), SidebarColumn.MinWidth, SidebarColumn.MaxWidth);
                if (Math.Abs(to - SidebarColumn.ActualWidth) >= 1) KeepSidebarWidth(to);
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    const double SidebarStep = 16;

    async void KeepSidebarWidth(double width)
    {
        SetSidebarWidth(width);
        if (Vm is { } vm) await vm.SaveSidebarWidthAsync(SidebarColumn.Width.Value);
    }

    /// Back to the default, kept as such also when the window has no room for it now.
    async void ResetSidebarWidth()
    {
        SetSidebarWidth(Witnix.Core.Settings.UiSettings.DefaultSidebarWidth);
        if (Vm is { } vm) await vm.SaveSidebarWidthAsync(Witnix.Core.Settings.UiSettings.DefaultSidebarWidth);
    }

    const double RailWidth = 52, MinBrandWidth = 160;

    ColumnDefinition SidebarColumn => Body.ColumnDefinitions[0];

    // the notes' left edge: dragging it left widens them
    double? notesDragFrom;
    double notesWidthFrom;

    void OnNotesEdgePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm?.Selected is not { } rec || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        notesDragFrom = e.GetPosition(this).X;
        notesWidthFrom = rec.NotesPanelWidth;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    void OnNotesEdgeMoved(object? sender, PointerEventArgs e)
    {
        if (notesDragFrom is not { } from || Vm?.Selected is not { } rec) return;
        rec.NotesPanelWidth = Math.Clamp(notesWidthFrom + from - e.GetPosition(this).X,
            Witnix.Core.Settings.UiSettings.MinNotesWidth, Math.Max(Witnix.Core.Settings.UiSettings.MinNotesWidth, Vm!.NotesWidthLimit));
    }

    async void OnNotesEdgeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (notesDragFrom is null) return;
        notesDragFrom = null;
        e.Pointer.Capture(null);
        if (Vm is { Selected: { } rec } vm) await vm.SaveNotesWidthAsync(rec.NotesPanelWidth);
    }

    async void OnNotesEdgeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is not { Selected: { } rec } vm) return;
        rec.NotesPanelWidth = Witnix.Core.Settings.UiSettings.DefaultNotesWidth;
        await vm.SaveNotesWidthAsync(rec.NotesPanelWidth);
    }

    void SetSidebarWidth(double width) =>
        SidebarColumn.Width = new GridLength(Math.Clamp(width, SidebarColumn.MinWidth, SidebarColumn.MaxWidth));

    void AlignToSidebar()
    {
        var w = SidebarColumn.Width.IsAbsolute ? SidebarColumn.Width.Value : SidebarColumn.ActualWidth;
        // the top bar's first column has the button and the name, whatever the sidebar takes
        TopColumns.ColumnDefinitions[0].Width = new GridLength(Math.Max(w + 12, MinBrandWidth + Brand.Margin.Left));
        Loading.ColumnDefinitions[0].Width = new GridLength(w);
        if (Vm is { } vm) vm.NotesWidthLimit = Witnix.Core.Settings.UiSettings.NotesLimit(ClientSize.Width, w);
    }

    /// The sidebar and the notes as wide as dragged, but never so wide that the conversation is
    /// squeezed out: narrower in a smaller window, back to their width when it grows again.
    void FitPanels()
    {
        if (Vm is not { } vm) return;
        SidebarEdge.IsVisible = !vm.SidebarCollapsed;
        if (vm.SidebarCollapsed)
        {
            SidebarColumn.MinWidth = SidebarColumn.MaxWidth = RailWidth;
            SidebarColumn.Width = new GridLength(RailWidth);
            AlignToSidebar();
            return;
        }
        SidebarColumn.MaxWidth = Witnix.Core.Settings.UiSettings.SidebarLimit(ClientSize.Width, vm.Wide);
        SidebarColumn.MinWidth = Witnix.Core.Settings.UiSettings.MinSidebarWidth;
        // a narrow window keeps more of itself for the recording, unless the list was given its width by hand
        SetSidebarWidth(!vm.Wide && vm.SidebarWidth == Witnix.Core.Settings.UiSettings.DefaultSidebarWidth
            ? Witnix.Core.Settings.UiSettings.NarrowSidebarWidth : vm.SidebarWidth); // aligns, and limits the notes for it
        AlignToSidebar();
    }

    /// Below this width the notes become a tab instead of a column beside the conversation.
    const double WideWidth = 1180;

    /// For tests and previews: an already built view model.
    public MainWindow(MainViewModel vm) : this()
    {
        DataContext = vm;
        Watch(vm);
        ShowLoaded();
    }

    MeetingEndWindow? meetingEndWindow;
    PromptAskWindow? promptAskWindow;

    void ShowPromptAsk(MainViewModel vm)
    {
        if (promptAskWindow is { } open)
        {
            promptAskWindow = null;
            // gone from the Host (answered elsewhere): closing it must not answer
            if (open.DataContext is PromptAskViewModel old) old.Answered = true;
            open.Close();
        }
        if (vm.PromptAsk is not { } ask) return;
        var window = promptAskWindow = new PromptAskWindow(ask, ((ISettingsStore)vm).Current.Ui);
        window.Closed += (_, _) =>
        {
            if (promptAskWindow == window) promptAskWindow = null;
        };
        window.Show();
    }

    void Watch(MainViewModel vm)
    {
        vm.Wide = ClientSize.Width >= WideWidth;
        FitPanels();
        vm.PropertyChanged += OnVmChanged;
        WatchRecording(vm.Selected);
        WatchLive(vm.Live);
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.PropertyName)
        {
            // "Did the meeting end?" stays on top of the meeting app, which is where the user is
            case nameof(MainViewModel.MeetingEnd) when vm.MeetingEnd is not null && meetingEndWindow is null:
                meetingEndWindow = new MeetingEndWindow { DataContext = vm };
                meetingEndWindow.Closed += (_, _) => meetingEndWindow = null;
                meetingEndWindow.Show();
                break;
            case nameof(MainViewModel.MeetingEnd) when vm.MeetingEnd is null:
                meetingEndWindow?.Close();
                break;
            // "Run a prompt?" also with the window in the tray
            case nameof(MainViewModel.PromptAsk):
                ShowPromptAsk(vm);
                break;
            case nameof(MainViewModel.SidebarCollapsed):
                Motion.Slide(FitPanels, Motion.Slow, MainColumn, TopSearch);
                // the focus that was in what folded away goes to what brings it back
                if (vm.SidebarCollapsed)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (FocusManager?.GetFocusedElement() is not Control { IsEffectivelyVisible: true }) SidebarToggle.Focus();
                    }, DispatcherPriority.Background);
                break;
            case nameof(MainViewModel.IsRecording):
                RecordingChanged?.Invoke(vm.IsRecording);
                UpdateScreenshotKey(vm.IsRecording);
                break;
            case nameof(MainViewModel.IsPaused):
                PausedChanged?.Invoke(vm.IsPaused);
                break;
            case nameof(MainViewModel.Selected):
                WatchRecording(vm.Selected);
                break;
            case nameof(MainViewModel.Live):
                WatchLive(vm.Live);
                break;
        }
    }

    RecordingViewModel? watchedRecording;

    /// The recording asks to bring a segment into view (next turn, find, search hit).
    void WatchRecording(RecordingViewModel? rec)
    {
        if (watchedRecording is not null)
        {
            watchedRecording.ScrollRequested -= ScrollTo;
            watchedRecording.FollowRequested -= FollowTo;
            watchedRecording.NoteTimeRequested -= ShowNoteTime;
            watchedRecording.PropertyChanged -= OnRecordingChanged;
        }
        watchedRecording = rec;
        if (rec is null) return;
        rec.ScrollRequested += ScrollTo;
        rec.FollowRequested += FollowTo;
        rec.NoteTimeRequested += ShowNoteTime;
        rec.PropertyChanged += OnRecordingChanged;
    }

    /// The notes take the conversation's place in sight; giving it back, it is what fades in.
    void OnRecordingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecordingViewModel.NotesExpanded) && Vm?.Selected?.NotesExpanded == true && this.FindDescendant<Border>("NotesPanel") is { } notes)
            Motion.Slide(() => { }, Motion.Slow, notes);
    }

    /// Where the notes say a time comes into sight; they are read then, as the click left their text.
    void ShowNoteTime(double seconds) => Dispatcher.UIThread.Post(() => this.FindDescendant<MarkdownView>("NotesView")?.ShowTime(seconds), DispatcherPriority.Background);

    LiveSession? watchedLive;

    /// Live text keeps the newest line in view.
    // Ctrl+Alt+S takes a screenshot of the meeting from any program, but only while recording:
    // the key is not taken from other programs the rest of the time
    bool screenshotKeyOn;
#if !MACOS
    const int ScreenshotKeyId = 0x5754;
    bool screenshotKeyHooked;
#endif

    void UpdateScreenshotKey(bool recording)
    {
#if MACOS
        if (recording && !screenshotKeyOn) screenshotKeyOn = Native.HotKey.Register(() => Dispatcher.UIThread.Post(() => _ = Vm?.ScreenshotAsync()));
        else if (!recording && screenshotKeyOn)
        {
            Native.HotKey.Unregister();
            screenshotKeyOn = false;
        }
#else
        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == 0) return;
        if (!screenshotKeyHooked)
        {
            Avalonia.Controls.Win32Properties.AddWndProcHookCallback(this, OnWindowMessage);
            screenshotKeyHooked = true;
        }
        if (recording && !screenshotKeyOn) screenshotKeyOn = ScreenshotKey.Register(handle, ScreenshotKeyId);
        else if (!recording && screenshotKeyOn)
        {
            ScreenshotKey.Unregister(handle, ScreenshotKeyId);
            screenshotKeyOn = false;
        }
#endif
    }

#if !MACOS
    nint OnWindowMessage(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == ScreenshotKey.Message && wParam == ScreenshotKeyId)
        {
            handled = true;
            if (Vm is { } vm) _ = vm.ScreenshotAsync();
        }
        return 0;
    }
#endif

    void WatchLive(LiveSession? live)
    {
        if (watchedLive is not null) watchedLive.Lines.CollectionChanged -= OnLiveLines;
        watchedLive = live;
        if (live is not null) live.Lines.CollectionChanged += OnLiveLines;
    }

    void OnLiveLines(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => this.FindDescendant<ScrollViewer>("LiveScroll")?.ScrollToEnd(), DispatcherPriority.Background);

    void ScrollTo(SegmentViewModel segment) => Dispatcher.UIThread.Post(() =>
    {
        if (this.FindDescendant<ListBox>("Transcript") is not { } list || segment.Turn is not { } turn) return;
        list.ScrollIntoView(turn);
    }, DispatcherPriority.Background);

    /// Keeps the sentence being heard in sight: while it is, nothing moves; else it goes to the
    /// upper third, with what comes next below it. By the sentence, as a turn can be taller than the view.
    void FollowTo(SegmentViewModel segment) => Dispatcher.UIThread.Post(() =>
    {
        if (this.FindDescendant<ListBox>("Transcript") is not { IsEffectivelyVisible: true, Scroll: ScrollViewer scroll } list
            || segment.Turn is not { } turn || !list.Items.Contains(turn)) return;
        // far away: this only brings it to the edge of the view
        var far = list.ContainerFromItem(turn) is null;
        if (far)
        {
            list.ScrollIntoView(turn);
            list.UpdateLayout();
        }
        if (list.ContainerFromItem(turn) is not { } row
            || Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(row).OfType<TurnText>().FirstOrDefault() is not { } text
            || text.BoundsOf(segment) is not { } sentence || Avalonia.VisualExtensions.TranslatePoint(text, sentence.Position, scroll) is not { } at) return;
        const double edge = 32;
        if (!far && at.Y >= edge && at.Y + sentence.Height <= scroll.Viewport.Height - edge) return;
        var to = scroll.Offset.Y + at.Y - scroll.Viewport.Height / 3;
        Motion.ScrollTo(scroll, to);
    }, DispatcherPriority.Background);

    // the user scrolls the conversation (wheel, bar or keys): it stops following the audio
    void OnTranscriptAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (sender is not ListBox list) return;
        list.RemoveHandler(PointerWheelChangedEvent, OnTranscriptWheel);
        list.RemoveHandler(PointerPressedEvent, OnTranscriptPressed);
        list.RemoveHandler(KeyDownEvent, OnTranscriptKey);
        list.AddHandler(PointerWheelChangedEvent, OnTranscriptWheel, RoutingStrategies.Tunnel);
        list.AddHandler(PointerPressedEvent, OnTranscriptPressed, RoutingStrategies.Tunnel);
        list.AddHandler(KeyDownEvent, OnTranscriptKey, RoutingStrategies.Tunnel);
    }

    void OnTranscriptWheel(object? sender, Avalonia.Input.PointerWheelEventArgs e) => Vm?.Selected?.StopFollowing();

    void OnTranscriptPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (e.Source is Avalonia.Visual source && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(source, includeSelf: true) is not null)
            Vm?.Selected?.StopFollowing();
    }

    void OnTranscriptKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is Avalonia.Input.Key.Up or Avalonia.Input.Key.Down or Avalonia.Input.Key.PageUp or Avalonia.Input.Key.PageDown or Avalonia.Input.Key.Home or Avalonia.Input.Key.End
            && e.Source is not TextBox) Vm?.Selected?.StopFollowing();
    }

    /// "Screen 1 (main)", "Screen 2"...: the screens a notice can be sent to, in the system's order.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        // a whole screen for the screenshot: its pixels, by its place in the list
        if (DataContext is MainViewModel vm)
            vm.ScreenBounds = i => Screens.All.ElementAtOrDefault(i) is { } s ? (s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height) : null;
    }

    List<string> ScreenNames() => Screens.All.Select((s, i) =>
        Tr.Format("settings.notice.screen", i + 1) + (s.IsPrimary ? " (" + Tr.Get("settings.notice.main") + ")" : "") + $" - {s.Bounds.Width}x{s.Bounds.Height}").ToList();

    Task? connecting;

    /// Connects to the Host, once: when the window opens, or before that when the app starts in
    /// the tray.
    public Task ConnectAsync() => connecting ??= ConnectOnceAsync();

    async Task ConnectOnceAsync()
    {
        if (DataContext is not null) return; // built with its view model (tests, previews)
        try
        {
            supervisor = new HostSupervisor(link, HostConnection.ConnectAsync);
            await supervisor.StartAsync();
            if (quitting || leaving) return; // quit while connecting: its Host was told to exit
            player = new PlayerAdapter();
            var vm = new MainViewModel(link, a => Dispatcher.UIThread.Post(a), player);
            DataContext = vm;
            Watch(vm);
            Follow(supervisor, vm);
            await vm.LoadAsync();
            FitPanels(); // the widths kept from last time, now that the settings are read
            var settings = await vm.GetSettingsAsync();
            MainViewModel.ApplyLook(settings);
            ShowLoaded();
            if (!settings.Ui.SetupDone && IsVisible) _ = Dispatcher.UIThread.InvokeAsync(() => FirstRunAsync(vm, link));
            var updates = this.updates = new Updates(settings.Ui.BetaUpdates);
            var updateVm = vm.Updates = new UpdateViewModel(updates, () => _ = QuitAsync(restart: true), a => Dispatcher.UIThread.Post(a));
            // in the background: the window is usable while it checks
            _ = Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await updateVm.CheckCommand.ExecuteAsync(null);
                if (updateVm.IsReady) vm.Warning = Tr.Format("update.ready", updates.ReadyVersion);
            });
        }
        catch (Exception e)
        {
            Content = new TextBlock { Text = Tr.Format("error.start", e.Message), Margin = new Avalonia.Thickness(24), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        }
    }

    static void Follow(HostSupervisor supervisor, MainViewModel vm)
    {
        supervisor.Lost += vm.OnHostLost;
        supervisor.Restored += async () => await vm.OnHostRestoredAsync();
        supervisor.Failed += vm.OnHostFailed;
        vm.RetryHost = supervisor.Retry;
    }

    /// A dialog about the recording in progress closes when the Host, and so the recording, is gone.
    internal static void CloseIfHostDrops(MainViewModel vm, Window dialog)
    {
        void Close() => dialog.Close();
        vm.HostDropped += Close;
        dialog.Closed += (_, _) => vm.HostDropped -= Close;
    }

    /// The guide, on first run. Someone who already has the models (an update from a version
    /// without the guide) does not need it: it is marked done without showing.
    async Task FirstRunAsync(MainViewModel vm, Contracts.IHostApi host)
    {
        try
        {
            var settings = await host.GetSettingsAsync();
            if ((await host.GetModelsStatusAsync()).TranscriptionReady || vm.HasRecordings)
            {
                settings.Ui.SetupDone = true;
                await host.SaveSettingsAsync(settings);
                return;
            }
            await ShowSetupAsync(vm, host, settings);
        }
        catch (Exception)
        {
            // no guide this time; it is offered again next start
        }
    }

    async Task ShowSetupAsync(MainViewModel vm, Contracts.IHostApi host, Core.Settings.AppSettings settings)
    {
        var setup = new SetupViewModel(host, settings, a => Dispatcher.UIThread.Post(a));
        await setup.LoadAsync();
        await new SetupWindow(setup).ShowDialog(this);
        await vm.LoadAsync(); // the microphone and language chosen there
    }

    /// The skeleton goes, the window shows what was read.
    void ShowLoaded()
    {
        Motion.SetShown(Loading, false);
        Body.IsVisible = TopSearch.IsVisible = TopTools.IsVisible = SidebarToggle.IsVisible = true;
        // it comes in over the shapes that held its place, the lists' rows one after the other
        foreach (var part in new Control[] { Body, TopSearch, TopTools, SidebarToggle }) Motion.Enter(part, Entrance.Fade);
        Sidebar.ComeIn();
    }

    bool quitting;
    bool leaving; // past every question, waiting for the Host to be let go

    /// Raised when recording starts or stops (the tray shows it).
    public event Action<bool>? RecordingChanged;

    /// Raised when the recording is paused or resumed (the tray shows it).
    public event Action<bool>? PausedChanged;

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public async Task TogglePauseFromTrayAsync()
    {
        if (Vm is { } vm) await vm.TogglePauseCommand.ExecuteAsync(null);
    }

    public async Task ToggleRecordFromTrayAsync()
    {
        if (Vm is { } vm) await vm.ToggleRecordCommand.ExecuteAsync(null);
    }

    /// "Quit" in the tray or the app menu.
    public void Quit() => _ = QuitAsync();

    void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void OnMaximize(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnCloseWindow(object? sender, RoutedEventArgs e) => Close();

    // opened maximized (a shortcut set to "Maximized", say), the window has no normal place of its
    // own yet: the first time it is restored, it goes to the middle of its screen, as when it opens normal
    bool placed;

    void CenterIfNeverPlaced(WindowState from)
    {
        if (placed || !IsVisible) return;
        if (WindowState == WindowState.Normal && from is WindowState.Maximized or WindowState.FullScreen)
        {
            placed = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (WindowState != WindowState.Normal || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
                var area = screen.WorkingArea;
                var size = Avalonia.PixelSize.FromSize(FrameSize ?? Bounds.Size, screen.Scaling);
                Position = new Avalonia.PixelPoint(area.X + Math.Max(0, (area.Width - size.Width) / 2), area.Y + Math.Max(0, (area.Height - size.Height) / 2));
            }, DispatcherPriority.Background);
        }
    }

    const double MacButtonsRoom = 80;

    /// The room macOS' buttons take in the top bar; in full screen they are not there.
    void ClearMacButtons()
    {
        Brand.Margin = new Avalonia.Thickness(WindowState == WindowState.FullScreen ? 0 : MacButtonsRoom, 0, 0, 0);
        AlignToSidebar();
    }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && OperatingSystem.IsMacOS() && Brand is not null) ClearMacButtons();
        // maximize and restore have different icons
        if (change.Property == WindowStateProperty && this.FindControl<IconView>("MaximizeIcon") is { } icon)
            icon.Data = Theming.Themes.Icon(WindowState == WindowState.Maximized ? "window-restore" : "window-maximize");
        if (change.Property == WindowStateProperty) CenterIfNeverPlaced(change.OldValue is WindowState from ? from : WindowState.Normal);
        if (change.Property == ClientSizeProperty && Vm is { } vm)
        {
            vm.Wide = ClientSize.Width >= WideWidth;
            FitPanels();
        }
    }

    /// macOS: Quit in the Dock or the menu, or the Mac shutting down; also with the window never
    /// shown. Saying no and quitting a moment later would call the shutdown off, so the Host is
    /// told here, unless there is a recording to ask about.
    public void OnShutdownRequested(Avalonia.Controls.ApplicationLifetimes.ShutdownRequestedEventArgs e)
    {
        if (quitting) return;
        if (Vm?.IsRecording == true)
        {
            e.Cancel = true;
            _ = QuitAsync(osShutdown: true);
            return;
        }
        quitting = true;
        _ = supervisor?.StopAsync();
        try
        {
            Task.Run(() => link.ShutdownAsync()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException) { /* the Host is gone already */ }
        updates?.ApplyOnExit(false);
    }

    /// Closing the window keeps the app in the tray (recording and processing go on), unless
    /// that is turned off in the settings; then it quits.
    void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (quitting) return;
        e.Cancel = true;
        if (Vm?.CloseToTray != false && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            Hide();
            return;
        }
        _ = QuitAsync(osShutdown: e.CloseReason == WindowCloseReason.OSShutdown);
    }

    /// Quitting stops the Host too (pending jobs stay queued on disk and resume next time). A
    /// recording in progress is stopped and saved first, after asking.
    internal async Task QuitAsync(bool restart = false, bool osShutdown = false)
    {
        // Windows is closing everything: no new Host from before the question on
        if (osShutdown) _ = supervisor?.StopAsync();
        if (Vm?.IsRecording == true)
        {
            ShowFromTray();
            var confirm = new ConfirmWindow(Tr.Get("quit.title"), Tr.Get("quit.recording"), Tr.Get("quit.confirm"));
            CloseIfHostDrops(Vm, confirm);
            if (!await confirm.ShowDialog<bool>(this))
            {
                supervisor?.Resume();
                return;
            }
        }
        // never in the way of a shutdown
        else if (!osShutdown && Vm is { HasUnsavedText: true } unsaved)
        {
            // a Host that does not answer is not waited for long
            if (link.Connected) await Task.WhenAny(unsaved.SaveBeforeQuitAsync(), QuitDelay(TimeSpan.FromSeconds(10)));
            if (unsaved.HasUnsavedText)
            {
                ShowFromTray();
                var why = Tr.Get(link.Connected ? "quit.unsaved_failed" : "quit.unsaved");
                if (!await new ConfirmWindow(Tr.Get("quit.title"), why, Tr.Get("quit.anyway")).ShowDialog<bool>(this)) return;
            }
        }
        leaving = true;
        // no reconnection from here on. An attempt under way is waited for, as long as it can
        // take (30 s for the pipe, 30 s for the Hello), so that no Host it started is left
        if (supervisor?.StopAsync() is { IsCompleted: false } attempt)
        {
            if (!osShutdown) Hide();
            await Task.WhenAny(attempt, QuitDelay(TimeSpan.FromSeconds(osShutdown ? 5 : 65)));
        }
        try
        {
            await link.ShutdownAsync();
        }
        catch (Exception) { /* the Host is gone already */ }
        updates?.ApplyOnExit(restart);
        quitting = true;
        Close();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    /// "Settings…" in macOS' menu bar, which answers with the window hidden or another one open too.
    public void ShowSettings()
    {
        ShowFromTray();
        if (OwnedWindows.Count == 0) OnSettings(null, new RoutedEventArgs());
    }

    async void OnSettings(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var settings = new SettingsViewModel(await vm.GetSettingsAsync(), await vm.HasTokenAsync(), store: vm, version: updates?.CurrentVersion, screens: ScreenNames())
        {
            Updates = vm.Updates,
            StartAtLogin = Program.StartAtLogin(updates?.IsVelopackInstall == true),
            CaptureExclusion = Program.CaptureExclusion,
        };
        // as the old title-bar panel did: opening looks again, unless a version is already waiting
        vm.Updates?.OnOpened();
        var window = new SettingsWindow(settings);
        var guide = false;
        settings.GuideRequested += () =>
        {
            guide = true;
            window.Close();
        };
        await window.ShowDialog(this);
        if (guide && supervisor is not null) await ShowSetupAsync(vm, link, await vm.GetSettingsAsync());
    }

    /// The box correcting a sentence: Enter saves, Esc gives up.
    async void OnEditKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (sender is not Control { DataContext: TurnViewModel turn }) return;
        if (e.Key == Avalonia.Input.Key.Enter)
        {
            e.Handled = true;
            await turn.CommitEditAsync();
        }
        else if (e.Key == Avalonia.Input.Key.Escape)
        {
            e.Handled = true;
            turn.CancelEdit();
        }
    }

    async void OnEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TurnViewModel turn }) await turn.CommitEditAsync();
    }

    /// "Discard" while recording: asks, in a window of its own that keeps the recording by
    /// default (Enter and Escape both keep it), and only then stops and deletes it.
    internal async Task DiscardAsync()
    {
        if (Vm is not { Selected: { Live: { CanDiscard: true } live } rec } vm) return;
        var message = rec.PartPending && rec.HasTranscript
            ? Tr.Format("discard.part", live.Elapsed)
            : Tr.Format("discard.message", live.Elapsed);
        var dialog = new DiscardWindow(message);
        CloseIfHostDrops(vm, dialog);
        if (await dialog.ShowDialog<bool>(this)) await vm.DiscardRecordingAsync();
    }

    /// Deletes every selected recording (Ctrl/Shift+click selects several), after asking.
    internal Task DeleteSelectedAsync() => DeleteAsync(SelectedRecordings());

    /// The header's "Delete": the open recording; with it, what else is selected only when it is
    /// part of that selection (folded away, it is not).
    internal Task DeleteOpenAsync()
    {
        var items = SelectedRecordings();
        return DeleteAsync(Vm?.Selected?.Item is { } open && !items.Contains(open) ? [open] : items);
    }

    internal async Task DeleteAsync(IReadOnlyList<RecordingItem> items)
    {
        if (Vm is not { } vm) return;
        // the Host skips the one being recorded: it is not to be listed as going
        var stays = items.FirstOrDefault(vm.IsBeingRecorded) is { } live ? Tr.Format("delete.live_stays", live.Title) : null;
        if (stays is not null) items = items.Where(i => !vm.IsBeingRecorded(i)).ToList();
        if (items.Count == 0)
        {
            if (stays is not null) vm.Error = stays;
            return;
        }
        var message = items.Count == 1 ? Tr.Format("delete.one", items[0].Title) : Tr.Format("delete.many", items.Count) + "\n\n" + MainViewModel.Listed(items);
        if (stays is not null) message += "\n\n" + stays;
        var confirm = new ConfirmWindow(Tr.Get("delete.title"), message, Tr.Get("delete.confirm"));
        if (!await confirm.ShowDialog<bool>(this)) return;
        var left = await vm.DeleteAsync(items);
        if (left.Count == 0) return;
        var forGood = left.Count == 1 ? Tr.Format("delete.permanent.one", left[0].Title) : Tr.Format("delete.permanent.many", left.Count) + "\n\n" + MainViewModel.Listed(left);
        var again = new ConfirmWindow(Tr.Get("delete.permanent.title"), forGood, Tr.Get("delete.permanent.confirm"));
        if (await again.ShowDialog<bool>(this)) await vm.DeletePermanentlyAsync(left);
    }

    /// The recordings selected in the list (or in the two panes), or the open one.
    internal IReadOnlyList<RecordingItem> SelectedRecordings()
    {
        var items = Vm?.Marked ?? [];
        return items.Count == 0 && Vm?.SelectedItem is { } one ? [one] : items;
    }

    /// "Move to…": asks where, then moves. The list's selection is taken before asking.
    /// False when nothing moved.
    internal async Task<bool> MoveAsync(IReadOnlyList<RecordingItem> items)
    {
        if (Vm is not { } vm || items.Count == 0) return false;
        var dialog = new MoveWindow(new MoveViewModel(vm.Folders(), items.Count, MainViewModel.Listed(items)));
        return await dialog.ShowDialog<FolderOption?>(this) is { } chosen && await vm.MoveAsync(items, chosen.Destination);
    }

    // in a narrow box the smart search button is its icon alone, so that the placeholder is whole
    const double NarrowSearch = 420;

    void FitSearch(double width)
    {
        var narrow = width < NarrowSearch;
        ByMeaningText.IsVisible = !narrow;
        SearchBox.Padding = new Avalonia.Thickness(36, 8, narrow ? 38 : 136, 8);
        TopSearch.Margin = new Avalonia.Thickness(0, 0, narrow ? 12 : 24, 0);
    }

    async void OnSearchKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter && Vm is { } vm) await vm.SearchCommand.ExecuteAsync(null);
        if (e.Key == Avalonia.Input.Key.Escape) Vm?.ClearSearchCommand.Execute(null);
        if (e.Key == Avalonia.Input.Key.Down && Vm is { ShowingResults: true })
        {
            Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<SidebarView>().FirstOrDefault()?.FocusResults();
            e.Handled = true;
        }
    }

    void OnFindKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter) Vm?.Selected?.FindNextCommand.Execute(null);
        if (e.Key == Avalonia.Input.Key.Escape) Vm?.Selected?.ToggleFindCommand.Execute(null);
    }

    /// The focus is in a text box, or in the notes being written: they have their own undo.
    bool Typing => FocusManager?.GetFocusedElement() is var focused && (focused is TextBox || Vm?.Selected?.EditingNotes == true && InNotes(focused as Avalonia.Visual));

    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Avalonia.Input.Key.F2 && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
        {
            Rename();
            e.Handled = true;
        }
        // not from a box: there Escape is about what is typed
        if (!e.Handled && e.Key == Avalonia.Input.Key.Escape && Vm is { BatchActive: true } batch && !Typing)
        {
            batch.EndBatch();
            e.Handled = true;
        }
        if (!e.Handled && e.Key == Avalonia.Input.Key.F && e.KeyModifiers == (Shortcuts.Command | Avalonia.Input.KeyModifiers.Shift))
        {
            _ = Vm?.SetSidebarCollapsedAsync(false);
            // once the magnifier is in sight
            Dispatcher.UIThread.Post(() => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<SidebarView>().FirstOrDefault()?.OpenFilter(),
                DispatcherPriority.Background);
            e.Handled = true;
            return;
        }
        if (!e.Handled && Shortcuts.Redo is { KeyModifiers: not Avalonia.Input.KeyModifiers.Control } redo && redo.Matches(e) && !Typing && Vm?.Selected is { } edited)
        {
            _ = edited.RedoCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }
        if (e.Handled || e.KeyModifiers != Shortcuts.Command) return;
        var view = e.Key switch
        {
            Avalonia.Input.Key.D1 or Avalonia.Input.Key.NumPad1 => false,
            Avalonia.Input.Key.D2 or Avalonia.Input.Key.NumPad2 => true,
            _ => (bool?)null,
        };
        if (view is { } folders && Vm is { } shown)
        {
            _ = shown.SetViewAsync(folders);
            e.Handled = true;
            return;
        }
        if (e.Key == Avalonia.Input.Key.B)
        {
            _ = Vm?.ToggleSidebarCommand.ExecuteAsync(null);
            e.Handled = true;
            return;
        }
        if (e.Key == Avalonia.Input.Key.K)
        {
            var box = this.FindDescendant<TextBox>("SearchBox");
            box?.Focus();
            box?.SelectAll(); // typing starts a new search; what was there is one arrow away
            e.Handled = true;
            return;
        }
        if (Vm?.Selected is not { } rec) return;
        var typing = Typing;
        switch (e.Key)
        {
            case Avalonia.Input.Key.F:
                rec.FindVisible = true;
                Dispatcher.UIThread.Post(() => this.FindDescendant<TextBox>("FindBox")?.Focus(), DispatcherPriority.Background);
                e.Handled = true;
                break;
            case Avalonia.Input.Key.Z when !typing:
                _ = rec.UndoCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
            case Avalonia.Input.Key.Y when !typing:
                _ = rec.RedoCommand.ExecuteAsync(null);
                e.Handled = true;
                break;
        }
    }

    /// The selected recording's name is edited where it is: in its header, saved on leaving it.
    internal void Rename() => Dispatcher.UIThread.Post(() =>
    {
        if (this.FindDescendant<TextBox>("TitleBox") is not { } title) return;
        title.Focus();
        title.SelectAll();
    }, DispatcherPriority.Background); // after a menu gives the focus back

    // the actions of a recording's menu, the same in the sidebar's rows and in the header
    internal async Task ReprocessAsync()
    {
        if (Vm is { } vm) await vm.ReprocessCommand.ExecuteAsync(null);
    }

    async void OnTranscribe(object? sender, RoutedEventArgs e) => await ReprocessAsync();

    internal async Task CopyPathAsync()
    {
        if (Vm?.Selected is { } rec && Clipboard is { } clipboard) await clipboard.SetTextAsync(rec.Folder.Directory);
    }

    /// Two versions of the same notes: HTML, pasted formatted (Teams, Word), and Markdown for
    /// where only text goes.
    async void OnCopyNotes(object? sender, RoutedEventArgs e) => await CopyNotesAsync(c => c.Markdown, formatted: true);

    async void OnCopyNotesText(object? sender, RoutedEventArgs e) => await CopyNotesAsync(c => c.Text);

    async void OnCopyNotesMarkdown(object? sender, RoutedEventArgs e) => await CopyNotesAsync(c => c.Markdown);

    /// The tests put here one that fails.
    internal IClipboard? NotesClipboard { get; set; }

    /// Only the text goes when not `formatted`: with the HTML there, Word and Teams would take it.
    /// Each system names the HTML its own way, and takes it as UTF-8 bytes.
    async Task CopyNotesAsync(Func<NotesCopy, string> text, bool formatted = false)
    {
        if (Vm is not { Selected: { } rec } vm || (NotesClipboard ?? Clipboard) is not { } clipboard) return;
        // an async void handler: an exception here would end the app, and the clipboard fails in
        // more than one way (another program holding it, access denied)
        try
        {
            var copy = rec.CopyNotes(SelectedNotes());
            var item = new DataTransferItem();
            item.Set(DataFormat.Text, text(copy).ReplaceLineEndings());
            if (formatted)
            {
                if (OperatingSystem.IsWindows()) item.Set(DataFormat.CreateBytesPlatformFormat("HTML Format"), NotesExport.WindowsHtml(copy.Html));
                else item.Set(DataFormat.CreateBytesPlatformFormat("public.html"), NotesExport.HtmlDocument(copy.Html));
            }
            var data = new DataTransfer();
            data.Add(item);
            await clipboard.SetDataAsync(data);
        }
        catch (Exception ex)
        {
            vm.Error = Tr.Format("error.copy_notes", ex.Message);
            return;
        }
        try
        {
            await clipboard.FlushAsync(); // still there after the app closes
        }
        catch (Exception)
        {
            // the notes are on the clipboard all the same, while the app runs
        }
        vm.NotesCopied();
    }

    /// What is selected in the notes, read or being written, as Markdown; null for nothing.
    string? SelectedNotes()
    {
        if (Vm?.Selected is not { } rec) return null;
        var selected = rec.ShowNotesView ? this.FindDescendant<MarkdownView>("NotesView")?.SelectedRange()
            : this.FindDescendant<NotesEditor>("NotesEditor") is { } editor ? (editor.SelectionStart, editor.SelectionEnd) : null;
        return selected is var (start, end) && start < end && NotesEditor.Piece(rec.Notes, start, end) is { Length: > 0 } piece ? piece : null;
    }

    internal void OpenFolder()
    {
        if (Vm?.Selected is not { } rec || !Directory.Exists(rec.Folder.Directory)) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(rec.Folder.Directory) { UseShellExecute = true })?.Dispose();
    }

    internal async Task ExportAsync()
    {
        if (Vm?.Selected is not { } rec || StorageProvider is not { CanSave: true } storage) return;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = Tr.Get("export.title"),
            SuggestedFileName = (rec.Name.Length > 0 ? rec.Name : rec.Folder.Name) + ".txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(Tr.Get("export.text")) { Patterns = ["*.txt"] }],
        });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
        await writer.WriteAsync(rec.ExportText());
    }

    /// Leaving the notes for another part of the window saves them, and they are read again. The
    /// panel's buttons, its menus and the link's box are still the notes, and so is another window.
    void OnNotesLostFocus(object? sender, Avalonia.Input.FocusChangedEventArgs e)
    {
        if (Vm?.Selected is not { } rec) return;
        if (e.NewFocusedElement is null) rec.SaveNotesCommand.Execute(null); // the window may be closing
        // the recording may be another by then: these notes are the ones to save
        Dispatcher.UIThread.Post(async () =>
        {
            if (FocusManager?.GetFocusedElement() is not Avalonia.Visual focused || InNotes(focused) && Vm?.Selected == rec) return;
            await rec.SaveNotesCommand.ExecuteAsync(null);
            rec.EditingNotes = false;
        });
    }

    /// In the notes' panel, or in a menu or a box opened from it.
    bool InNotes(Avalonia.Visual? focused)
    {
        for (var v = focused; v is not null and not Window; v = (v as Avalonia.LogicalTree.ILogical)?.LogicalParent as Avalonia.Visual ?? v.GetVisualParent())
            if (v is Border { Name: "NotesPanel" }) return true;
        return false;
    }

    // writing in the empty notes is editing: the first letter does not turn them into notes to read
    void OnNotesGotFocus(object? sender, Avalonia.Input.FocusChangedEventArgs e)
    {
        if (Vm?.Selected is { } rec) rec.EditingNotes = true;
    }

    /// A click in the notes as they are read: the caret where it was, on the same height.
    void OnNotesEditAt(object? sender, EditAtEventArgs e)
    {
        if (sender is not MarkdownView view || this.FindDescendant<NotesEditor>("NotesEditor") is not { Parent: Avalonia.Visual host }) return;
        var y = view.TranslatePoint(new Avalonia.Point(0, e.Y), host)?.Y - (view.FindAncestorOfType<ScrollViewer>()?.Bounds.Y ?? 0);
        EditNotes(e.Offset, e.Offset)?.PutTheCaretAt(y ?? 0);
    }

    /// The notes formatted, with the last block a prompt or an agent added at the top.
    internal async Task ShowLastAddedNotesAsync()
    {
        if (Vm?.Selected is not { } rec) return;
        if (rec.EditingNotes) await rec.SaveNotesCommand.ExecuteAsync(null);
        rec.EditingNotes = false;
        // once laid out: the notes may have been in the other tab
        Dispatcher.UIThread.Post(() =>
        {
            if (this.FindDescendant<MarkdownView>("NotesView") is not { Parent: ScrollViewer scroll, LastAdded: { } added } view) return;
            if (Avalonia.VisualExtensions.TranslatePoint(added, default, view) is { } at) scroll.Offset = new Avalonia.Vector(0, at.Y);
        }, DispatcherPriority.Background);
    }

    /// The formatting bar over the notes as they are read acts on what is selected there, or at their end.
    void OnNotesEditRequested(object? sender, EventArgs e)
    {
        if (Vm?.Selected is not { EditingNotes: false } rec) return;
        var selected = rec.ShowNotesView ? this.FindDescendant<MarkdownView>("NotesView")?.SelectedRange() : null;
        EditNotes(selected?.Start, selected?.End)?.BringTheCaretIntoView();
    }

    NotesEditor? EditNotes(int? start = null, int? end = null)
    {
        if (Vm?.Selected is not { } rec || this.FindDescendant<NotesEditor>("NotesEditor") is not { } editor) return null;
        editor.Select(start ?? int.MaxValue, end ?? int.MaxValue);
        rec.EditingNotes = true;
        editor.FocusText();
        // the notes that were read are hidden with the focus in them, which takes it from the window once more
        Dispatcher.UIThread.Post(() =>
        {
            if (rec.EditingNotes && Vm?.Selected == rec && FocusManager?.GetFocusedElement() is null) editor.FocusText();
        }, DispatcherPriority.Loaded);
        return editor;
    }

    /// Opens a new issue for text an AI model produced that is wrong or inappropriate.
    async void OnReportProblem(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(ReportProblem.Url(ReportProblem.CurrentVersion)));

    /// Notes get "[mm:ss] " of where the meeting is, or the time of day without audio.
    void OnInsertTime(object? sender, EventArgs e)
    {
        if (Vm is { } vm) this.FindDescendant<NotesEditor>("NotesEditor")?.InsertTime($"[{vm.NoteTime()}]");
    }

    /// Playback through WASAPI; its end is reported on the UI thread.
    sealed class PlayerAdapter : IAudioPlayer, IDisposable
    {
        readonly Native.RecordingPlayer player = new();

        public event Action? Ended;

        public PlayerAdapter() => player.Ended += () => Dispatcher.UIThread.Post(() => Ended?.Invoke());

        public double Position => player.Position;

        public double Speed
        {
            get => player.Speed;
            set => player.Speed = value;
        }

        public void Play(string path, double fromSeconds) => player.Play(path, fromSeconds);
        public void Pause() => player.Pause();
        public void Release() => player.Release();
        public void Dispose() => player.Dispose();
    }
}

static class ControlExtensions
{
    public static T? FindDescendant<T>(this Control root, string name) where T : Control =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>().FirstOrDefault(c => c.Name == name);
}
