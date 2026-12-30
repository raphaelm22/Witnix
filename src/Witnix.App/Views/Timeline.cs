using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// The whole recording from left to right: how loud it is, with the part already heard in color,
/// who speaks when under it, and over it a mark for each time the notes point to. Click, drag or
/// use the arrows to go to a place; what is said there shows over the pointer.
public sealed class Timeline : Panel
{
    public static readonly StyledProperty<float[]?> PeaksProperty = AvaloniaProperty.Register<Timeline, float[]?>(nameof(Peaks));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<Timeline, double>(nameof(Progress));
    public static readonly StyledProperty<double> DurationProperty = AvaloniaProperty.Register<Timeline, double>(nameof(Duration));
    public static readonly StyledProperty<double[]?> MarksProperty = AvaloniaProperty.Register<Timeline, double[]?>(nameof(Marks));
    public static readonly StyledProperty<IReadOnlyList<VoiceSpan>?> VoicesProperty = AvaloniaProperty.Register<Timeline, IReadOnlyList<VoiceSpan>?>(nameof(Voices));
    public static readonly StyledProperty<string?> OnlyProperty = AvaloniaProperty.Register<Timeline, string?>(nameof(Only));
    public static readonly StyledProperty<IReadOnlyList<NotePin>?> PinsProperty = AvaloniaProperty.Register<Timeline, IReadOnlyList<NotePin>?>(nameof(Pins));
    public static readonly StyledProperty<SegmentViewModel?> PinnedProperty = AvaloniaProperty.Register<Timeline, SegmentViewModel?>(nameof(Pinned));
    public static readonly StyledProperty<ICommand?> SeekCommandProperty = AvaloniaProperty.Register<Timeline, ICommand?>(nameof(SeekCommand));
    public static readonly StyledProperty<ICommand?> PinCommandProperty = AvaloniaProperty.Register<Timeline, ICommand?>(nameof(PinCommand));
    public static readonly StyledProperty<Func<double, string>?> DescribeProperty = AvaloniaProperty.Register<Timeline, Func<double, string>?>(nameof(Describe));

    const double High = 56, WaveTop = 18, WaveHigh = 28, HeadTop = 15, VoicesTop = 50, VoicesHigh = 4;
    const double PinSide = 20, PinTop = -4, TipOver = 10, TipMost = 340;

    readonly Track track;
    readonly Border tip = new() { Classes = { "timetip" }, IsVisible = false, IsHitTestVisible = false, MaxWidth = TipMost };
    readonly TextBlock tipTime = new() { Classes = { "num" }, FontWeight = FontWeight.Bold }, tipText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    double tipAt;

    public Timeline()
    {
        Height = High;
        track = new Track(this);
        var words = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 8, Children = { tipTime, tipText } };
        Grid.SetColumn(tipText, 1);
        tip.Child = words;
        AutomationProperties.SetAccessibilityView(tip, AccessibilityView.Raw);
        Children.Add(track);
        Children.Add(tip);
    }

    public float[]? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public double Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }

    /// Where the parts of a continued meeting start (0–1): a thin line across the bars.
    public double[]? Marks { get => GetValue(MarksProperty); set => SetValue(MarksProperty, value); }

    public IReadOnlyList<VoiceSpan>? Voices { get => GetValue(VoicesProperty); set => SetValue(VoicesProperty, value); }

    /// The one speaker whose stretches stay lit; null for everyone.
    public string? Only { get => GetValue(OnlyProperty); set => SetValue(OnlyProperty, value); }

    public IReadOnlyList<NotePin>? Pins { get => GetValue(PinsProperty); set => SetValue(PinsProperty, value); }

    /// The sentence last gone to from a mark, which stays lit.
    public SegmentViewModel? Pinned { get => GetValue(PinnedProperty); set => SetValue(PinnedProperty, value); }

    /// Runs with the place as 0–1.
    public ICommand? SeekCommand { get => GetValue(SeekCommandProperty); set => SetValue(SeekCommandProperty, value); }

    public ICommand? PinCommand { get => GetValue(PinCommandProperty); set => SetValue(PinCommandProperty, value); }

    /// What is heard at a time, in words.
    public Func<double, string>? Describe { get => GetValue(DescribeProperty); set => SetValue(DescribeProperty, value); }

    IEnumerable<Button> PinButtons => Children.OfType<Button>();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (track is null) return;
        if (change.Property == PinsProperty) SetPins();
        else if (change.Property == PinnedProperty) LightPins();
        else if (change.Property == DurationProperty) InvalidateArrange();
        else if (change.Property == OnlyProperty) track.Light(change.GetOldValue<string?>(), change.GetNewValue<string?>());
        if (change.Property == PeaksProperty || change.Property == ProgressProperty || change.Property == MarksProperty || change.Property == VoicesProperty || change.Property == DurationProperty)
            track.InvalidateVisual();
    }

    void SetPins()
    {
        foreach (var old in PinButtons.ToList()) Children.Remove(old);
        foreach (var pin in Pins ?? [])
        {
            var button = new Button { Classes = { "pin" }, Width = PinSide, Height = PinSide, Tag = pin, Content = new IconView { Data = Themes.Icon("note-mark") } };
            AutomationProperties.SetName(button, Tr.Format("timeline.pin", pin.Time, pin.Line));
            button.Click += (_, _) => PinCommand?.Execute(pin);
            button.PointerEntered += (_, _) => Tell(pin.Seconds, pin.Line);
            button.PointerExited += (_, _) => Hush();
            button.GotFocus += (_, e) => { if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) Tell(pin.Seconds, pin.Line); };
            button.LostFocus += (_, _) => Hush();
            Children.Insert(Children.Count - 1, button); // under the words that show over it
        }
        LightPins();
    }

    void LightPins()
    {
        foreach (var button in PinButtons) button.Classes.Set("on", Pinned is not null && ((NotePin)button.Tag!).Segment == Pinned);
    }

    void Tell(double seconds, string words)
    {
        var shown = tip.IsVisible;
        tipAt = Duration > 0 ? seconds / Duration : 0;
        tipTime.Text = SegmentViewModel.Format(seconds);
        tipText.Text = words.ReplaceLineEndings(" ");
        tip.IsVisible = true;
        InvalidateMeasure();
        if (!shown) Motion.Enter(tip, Entrance.Fade);
    }

    void Hush() => tip.IsVisible = false;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        track.Measure(new Size(width, High));
        foreach (var pin in PinButtons) pin.Measure(new Size(PinSide, PinSide));
        tip.Measure(new Size(Math.Min(TipMost, Math.Max(width, 160)), 64));
        return new Size(width, High);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        track.Arrange(new Rect(0, 0, finalSize.Width, High));
        var last = double.NegativeInfinity;
        foreach (var button in PinButtons)
        {
            var x = Duration > 0 ? Math.Clamp(((NotePin)button.Tag!).Seconds / Duration, 0, 1) * finalSize.Width : 0;
            // one that would be on top of the last is left out: it is in the notes and in the conversation
            button.Opacity = x - last < PinSide / 2 ? 0 : 1;
            button.IsHitTestVisible = button.Focusable = button.Opacity > 0;
            if (button.Opacity > 0) last = x;
            button.Arrange(new Rect(x - PinSide / 2, PinTop, PinSide, PinSide));
        }
        var size = tip.DesiredSize;
        var left = Math.Clamp(tipAt * finalSize.Width - size.Width / 2, 0, Math.Max(0, finalSize.Width - size.Width));
        tip.Arrange(new Rect(new Point(left, PinTop - TipOver - size.Height), size));
        return finalSize;
    }

    /// What is drawn, and takes the pointer and the arrows.
    sealed class Track : Control
    {
        // how lit the stretches of the others are, while only one speaker's are looked at
        static readonly StyledProperty<double> OthersProperty = AvaloniaProperty.Register<Track, double>("Others", 1);
        const double Bar = 2, Pitch = 4, Dimmed = 0.18, SmallStep = 5, LargeStep = 15;

        readonly Timeline line;
        string? only;
        bool dragging, byKeyboard;

        static Track() => AffectsRender<Track>(OthersProperty);

        public Track(Timeline line)
        {
            this.line = line;
            Focusable = true;
            FocusAdorner = null; // the playhead shows it
            Cursor = new Cursor(StandardCursorType.Hand);
            AutomationProperties.SetName(this, Tr.Get("timeline.name"));
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        internal double Duration => line.Duration;
        internal double Seconds => line.Progress * line.Duration;

        internal void GoTo(double seconds)
        {
            var fraction = line.Duration > 0 ? Math.Clamp(seconds / line.Duration, 0, 1) : 0;
            if (line.SeekCommand?.CanExecute(fraction) == true) line.SeekCommand.Execute(fraction);
        }

        internal void Light(string? was, string? now)
        {
            only = now ?? was; // all come back: until they have, the one that was lit still is
            Transitions = Motion.Level == MotionLevel.None ? null : [new DoubleTransition { Property = OthersProperty, Duration = Motion.Base, Easing = Motion.Out }];
            SetValue(OthersProperty, now is null ? 1 : Dimmed);
            InvalidateVisual();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            byKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            InvalidateVisual();
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            byKeyboard = false;
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double? to = e.Key switch
            {
                Key.Left or Key.Down => Seconds - SmallStep,
                Key.Right or Key.Up => Seconds + SmallStep,
                Key.PageDown => Seconds - LargeStep,
                Key.PageUp => Seconds + LargeStep,
                Key.Home => 0,
                Key.End => Duration,
                _ => null,
            };
            if (to is not { } seconds || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            GoTo(seconds);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            dragging = true;
            e.Pointer.Capture(this);
            GoTo(At(e));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var at = At(e);
            if (dragging) GoTo(at);
            if (Duration > 0) line.Tell(at, line.Describe?.Invoke(at) ?? "");
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            line.Hush();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            dragging = false;
            e.Pointer.Capture(null);
        }

        double At(PointerEventArgs e) => Bounds.Width > 0 ? Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1) * Duration : 0;

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            // painted, the gaps between bars take clicks too
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            if (w < Pitch) return;
            var head = Math.Clamp(line.Progress, 0, 1) * w;
            Wave(context, w, head);
            Voices(context, w);
            foreach (var m in line.Marks ?? [])
                context.FillRectangle(Themes.Brush("TextFaint"), new Rect(Math.Clamp(m, 0, 1) * (w - 1), HeadTop, 1, VoicesTop - HeadTop - 2));
            var at = new Rect(Math.Clamp(head - 1, 0, w - 2), HeadTop, 2, High - HeadTop);
            if (byKeyboard) context.DrawRectangle(Themes.Brush("Accent"), null, new RoundedRect(at.Inflate(2), 3));
            context.DrawRectangle(Themes.Brush("Text"), null, new RoundedRect(at, 1));
        }

        void Wave(DrawingContext context, double w, double head)
        {
            var (played, rest) = (Themes.Brush("Accent"), Themes.Brush("WaveRest"));
            var bars = (int)((w + Pitch - Bar) / Pitch);
            const double mid = WaveTop + WaveHigh / 2;
            for (var i = 0; i < bars; i++)
            {
                // each bar shows the loudest of the peaks it covers
                float level = 0;
                if (line.Peaks is { Length: > 0 } peaks)
                {
                    var from = i * peaks.Length / bars;
                    var to = Math.Max(from + 1, (i + 1) * peaks.Length / bars);
                    for (var p = from; p < to && p < peaks.Length; p++) level = Math.Max(level, peaks[p]);
                }
                var half = Math.Max(1, Math.Sqrt(level) * WaveHigh / 2); // square root: quiet speech still shows
                var x = i * Pitch;
                context.DrawRectangle(x + Bar / 2 <= head ? played : rest, null, new RoundedRect(new Rect(x, mid - half, Bar, half * 2), Bar / 2));
            }
        }

        void Voices(DrawingContext context, double w)
        {
            if (Duration <= 0) return;
            var others = GetValue(OthersProperty);
            foreach (var span in line.Voices ?? [])
            {
                var from = Math.Clamp(span.Start / Duration, 0, 1) * w;
                var to = Math.Clamp(span.End / Duration, 0, 1) * w;
                // a pixel between two people; the shortest word still shows
                var place = new Rect(from, VoicesTop, Math.Max(1.5, to - from - 1), VoicesHigh);
                using var _ = context.PushOpacity(only is null || span.Speaker == only ? 1 : others);
                context.DrawRectangle(span.Color, null, new RoundedRect(place, Math.Min(VoicesHigh, place.Width) / 2));
            }
        }

        /// A slider in seconds, for who reads the screen aloud.
        sealed class Peer(Track track) : ControlAutomationPeer(track), IRangeValueProvider
        {
            public bool IsReadOnly => false;
            public double Minimum => 0;
            public double Maximum => track.Duration;
            public double Value => track.Seconds;
            public double SmallChange => SmallStep;
            public double LargeChange => LargeStep;
            public void SetValue(double value) => track.GoTo(value);
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        }
    }
}
