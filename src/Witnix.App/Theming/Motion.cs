using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Witnix.App.Theming;

/// How much may move.
public enum MotionLevel
{
    /// Nothing: every change is there at once (tests, the docs' screenshots).
    None,
    /// The system asks for less motion: things fade, none travels or grows.
    Reduced,
    Full,
}

/// How something comes into view, and leaves it the same way.
public enum Entrance
{
    None,
    /// In place.
    Fade,
    /// Up into its place: what is added to a page, or comes from the bottom edge.
    Rise,
    /// Down into its place: what comes from the top edge or from a field above it.
    Drop,
    /// Grows into its place: a sign that takes another's (play and pause, saved).
    Pop,
}

/// The app's motion: one set of times and curves, and what the views ask for by name.
///
/// What enters, leaves or slides runs on the compositor (opacity, translation and scale of the
/// drawn element): it costs no layout, goes on while the UI thread is busy, and leaves the
/// control's own Opacity, RenderTransform and IsVisible to the views and their tests.
public static partial class Motion
{
    // ── the scale ─────────────────────────────────────────────
    /// A press: under the finger, with no wait.
    public static TimeSpan Press { get; } = TimeSpan.FromMilliseconds(70);
    /// Colors under the pointer, and everything that leaves: it is no longer what is looked at.
    public static TimeSpan Fast { get; } = TimeSpan.FromMilliseconds(120);
    /// What comes into view, and what changes place nearby.
    public static TimeSpan Base { get; } = TimeSpan.FromMilliseconds(200);
    /// Whole panes, which travel further.
    public static TimeSpan Slow { get; } = TimeSpan.FromMilliseconds(280);
    /// Between one element of a group and the next.
    public static TimeSpan Step { get; } = TimeSpan.FromMilliseconds(16);

    /// Fast at first, then settles: what arrives answers at once.
    public static Easing Out { get; } = new SplineEasing(0.16, 1, 0.3, 1);
    /// Gathers speed: what leaves gets out of the way.
    public static Easing In { get; } = new SplineEasing(0.4, 0, 1, 1);
    /// Starts and stops gently: what goes from one place to another in sight.
    public static Easing Through { get; } = new SplineEasing(0.5, 0, 0.1, 1);

    const double Travel = 8, SmallTravel = 4, Grow = 0.7;
    const int MostSteps = 8; // a group is all there within a third of a second, however long

    // ── how much ──────────────────────────────────────────────
    static MotionStyles? styles;
    static bool wired;

    public static MotionLevel Level { get; private set; } = MotionLevel.None;

    /// Raised when the level changes.
    public static event Action? Changed;

    public static void Use(MotionLevel level)
    {
        if (level == Level) return;
        Level = level;
        if (level != MotionLevel.None && !wired)
        {
            wired = true;
            WirePopups();
        }
        if (Application.Current is { } app)
        {
            if (styles is not null) app.Styles.Remove(styles);
            styles = level == MotionLevel.Full ? new MotionStyles() : null;
            if (styles is not null) app.Styles.Add(styles);
        }
        Changed?.Invoke();
    }

    /// As the system asks (Windows: "Animation effects"; macOS: "Reduce motion").
    public static void FollowSystem() => Use(Native.MotionPreference.Reduced ? MotionLevel.Reduced : MotionLevel.Full);

    // ── what the views ask for ────────────────────────────────
    /// How the control comes into view as it is made: a dialog's content, a page, a line of live text.
    public static readonly AttachedProperty<Entrance> ArriveProperty =
        AvaloniaProperty.RegisterAttached<Control, Entrance>("Arrive", typeof(Motion));

    /// How the control comes into view whenever it becomes visible while its page is on screen.
    public static readonly AttachedProperty<Entrance> EnterProperty =
        AvaloniaProperty.RegisterAttached<Control, Entrance>("Enter", typeof(Motion));

    /// In the place of IsVisible, for what also leaves in motion: it is hidden once it has left.
    public static readonly AttachedProperty<bool> ShownProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Shown", typeof(Motion), true);

    /// Another value here is another page: the control comes into view again.
    public static readonly AttachedProperty<object?> PageProperty =
        AvaloniaProperty.RegisterAttached<Control, object?>("Page", typeof(Motion));

    /// The children come one after the other rather than all at once.
    public static readonly AttachedProperty<bool> CascadeProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Cascade", typeof(Motion));

    /// A list whose rows slide to their new places when others come or go.
    public static readonly AttachedProperty<bool> GlideProperty =
        AvaloniaProperty.RegisterAttached<ItemsControl, bool>("Glide", typeof(Motion));

    /// The control slides when what is before it in the layout takes or leaves room.
    public static readonly AttachedProperty<bool> MakesRoomProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("MakesRoom", typeof(Motion));

    static readonly AttachedProperty<IDisposable?> LeavingProperty =
        AvaloniaProperty.RegisterAttached<Control, IDisposable?>("Leaving", typeof(Motion));

    public static Entrance GetArrive(Control c) => c.GetValue(ArriveProperty);
    public static void SetArrive(Control c, Entrance value) => c.SetValue(ArriveProperty, value);
    public static Entrance GetEnter(Control c) => c.GetValue(EnterProperty);
    public static void SetEnter(Control c, Entrance value) => c.SetValue(EnterProperty, value);
    public static bool GetShown(Control c) => c.GetValue(ShownProperty);
    public static void SetShown(Control c, bool value) => c.SetValue(ShownProperty, value);
    public static object? GetPage(Control c) => c.GetValue(PageProperty);
    public static void SetPage(Control c, object? value) => c.SetValue(PageProperty, value);
    public static bool GetCascade(Control c) => c.GetValue(CascadeProperty);
    public static void SetCascade(Control c, bool value) => c.SetValue(CascadeProperty, value);
    public static bool GetGlide(ItemsControl c) => c.GetValue(GlideProperty);
    public static void SetGlide(ItemsControl c, bool value) => c.SetValue(GlideProperty, value);
    public static bool GetMakesRoom(Control c) => c.GetValue(MakesRoomProperty);
    public static void SetMakesRoom(Control c, bool value) => c.SetValue(MakesRoomProperty, value);

    /// For the text of what leaves: it keeps its last words when they are taken away.
    public static IValueConverter Keep { get; } = new KeepLast();

    static Motion()
    {
        Visual.IsVisibleProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (e.GetNewValue<bool>() && c.GetValue(EnterProperty) is not Entrance.None and var how) Enter(c, how);
        });
        ArriveProperty.Changed.AddClassHandler<Control>((c, _) =>
        {
            c.AttachedToVisualTree -= OnArrived;
            c.AttachedToVisualTree += OnArrived;
        });
        ShownProperty.Changed.AddClassHandler<Control>((c, e) => Show(c, e.GetNewValue<bool>()));
        PageProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (e.NewValue is null || !CanMove(c)) return;
            if (c.GetValue(CascadeProperty)) Cascade(c);
            else Enter(c, c.GetValue(EnterProperty));
        });
        GlideProperty.Changed.AddClassHandler<ItemsControl>((list, e) =>
        {
            if (e.GetNewValue<bool>()) _ = new Glider(list);
        });
        MakesRoomProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            if (!e.GetNewValue<bool>()) return;
            // only while on screen: the event would keep every row ever made
            void Follow() => FollowRoom(c);
            c.AttachedToVisualTree += (_, _) =>
            {
                Changed += Follow;
                Follow();
            };
            c.DetachedFromVisualTree += (_, _) => Changed -= Follow;
        });
    }

    /// On screen, where a movement would be seen.
    static bool CanMove(Control c) => Level != MotionLevel.None && c.IsAttachedToVisualTree() && c.IsEffectivelyVisible;

    // ── entering and leaving ──────────────────────────────────
    /// Brings a control that is already in its place into view.
    public static void Enter(Control c, Entrance how, TimeSpan delay = default)
    {
        if (how == Entrance.None || !CanMove(c) || ElementComposition.GetElementVisual(c) is not { } visual) return;
        if (Level == MotionLevel.Reduced) (how, delay) = (Entrance.Fade, default);
        var time = how == Entrance.Fade ? Fast : Base;
        Animate(visual, nameof(visual.Opacity), 0f, (float)c.Opacity, how == Entrance.Pop ? Fast : time, Out, delay);
        switch (how)
        {
            case Entrance.Rise: Animate(visual, nameof(visual.Translation), new Vector3D(0, Travel, 0), default, time, Out, delay); break;
            case Entrance.Drop: Animate(visual, nameof(visual.Translation), new Vector3D(0, -Travel, 0), default, time, Out, delay); break;
            case Entrance.Pop:
                Center(c, visual);
                Animate(visual, nameof(visual.Scale), new Vector3D(Grow, Grow, 1), new Vector3D(1, 1, 1), time, Out, delay);
                break;
        }
    }

    static void OnArrived(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (Level == MotionLevel.None || sender is not Control c) return;
        if (c.GetValue(CascadeProperty)) Cascade(c);
        else AfterLayout(c, () => Enter(c, c.GetValue(ArriveProperty)));
    }

    static void Show(Control c, bool on)
    {
        var back = c.GetValue(LeavingProperty);
        back?.Dispose();
        c.SetValue(LeavingProperty, null);
        if (on)
        {
            // on its way out: back again
            if (back is not null) Enter(c, c.GetValue(EnterProperty) is Entrance.None ? Entrance.Fade : c.GetValue(EnterProperty));
            else SetVisible(c, true);
            return;
        }
        if (!CanMove(c))
        {
            c.IsVisible = false;
            return;
        }
        c.SetValue(LeavingProperty, Leave(c, c.GetValue(EnterProperty), () =>
        {
            c.SetValue(LeavingProperty, null);
            SetVisible(c, false);
        }));
    }

    /// What is around it goes to its new place, rather than jump there.
    static void SetVisible(Control c, bool on)
    {
        if (c.IsVisible == on) return;
        List<Control> around = [];
        if (Level == MotionLevel.Full && c.IsAttachedToVisualTree())
            for (Visual? at = c; at?.GetVisualParent() is { } parent; at = parent)
                if (parent is Panel panel) around.AddRange(panel.Children.Where(other => other != at && !other.GetValue(MakesRoomProperty)));
        Slide(() => c.IsVisible = on, Base, [.. around]);
    }

    /// Takes a control out of view, then does what hides it. Disposing it before that calls it off.
    static IDisposable Leave(Control c, Entrance how, Action then)
    {
        if (ElementComposition.GetElementVisual(c) is not { } visual)
        {
            then();
            return new Nothing();
        }
        Animate(visual, nameof(visual.Opacity), null, 0f, Fast, In);
        if (Level == MotionLevel.Full && how is Entrance.Rise or Entrance.Drop)
            Animate(visual, nameof(visual.Translation), null, new Vector3D(0, how == Entrance.Rise ? SmallTravel : -SmallTravel, 0), Fast, In);
        return DispatcherTimer.RunOnce(() =>
        {
            then();
            Rest(c);
        }, Fast);
    }

    /// Drawn as it is, whatever was animated: what left may be shown again without an entrance.
    static void Rest(Control c)
    {
        if (ElementComposition.GetElementVisual(c) is not { } visual) return;
        var now = TimeSpan.FromMilliseconds(1);
        Animate(visual, nameof(visual.Opacity), null, (float)c.Opacity, now, Out);
        Animate(visual, nameof(visual.Translation), null, new Vector3D(), now, Out);
        Animate(visual, nameof(visual.Scale), null, new Vector3D(1, 1, 1), now, Out);
    }

    // ── groups ────────────────────────────────────────────────
    /// The children of a panel, or the rows of a list in sight, one after the other from the top.
    public static void Cascade(Control host)
    {
        if (Level == MotionLevel.None) return;
        var passes = 3; // a list just shown may have its rows only in the layout after this one
        AfterLayout(host, () =>
        {
            if (!CanMove(host)) return true;
            var step = 0;
            foreach (var child in Children(host).Where(c => c.IsVisible).OrderBy(c => c.Bounds.Y).ThenBy(c => c.Bounds.X))
                Enter(child, Entrance.Rise, Step * Math.Min(step++, MostSteps));
            return step > 0 || --passes == 0;
        });
    }

    static IEnumerable<Control> Children(Control host) => host switch
    {
        ItemsControl list => list.GetRealizedContainers(),
        Panel panel => panel.Children,
        Decorator { Child: { } only } => [only],
        _ => [],
    };

    /// A list's rows, by what they show: a row's container may go to another item.
    sealed class Glider
    {
        readonly ItemsControl list;
        Dictionary<object, Point>? before;

        public Glider(ItemsControl list)
        {
            this.list = list;
            ((INotifyCollectionChanged)list.ItemsView).CollectionChanged += OnChanged;
        }

        // several changes are one movement: from where the rows were before the first of them
        void OnChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (before is not null || !CanMove(list)) return;
            before = Places();
            AfterLayout(list, () =>
            {
                var was = before ?? [];
                before = null;
                if (!CanMove(list)) return;
                if (was.Count == 0) Cascade(list);
                // none of them left: other contents (each letter of a search), not a movement
                else if (list.GetRealizedContainers().Any(row => row.DataContext is { } item && was.ContainsKey(item))) Slide(was);
            });
        }

        void Slide(Dictionary<object, Point> was)
        {
            foreach (var row in list.GetRealizedContainers())
            {
                if (row.DataContext is not { } item || row.TranslatePoint(default, list) is not { } at) continue;
                if (!was.TryGetValue(item, out var from)) Enter(row, Entrance.Fade);
                else if (Math.Abs(from.Y - at.Y) < list.Bounds.Height) SlideFrom(row, from - at);
            }
        }

        Dictionary<object, Point> Places()
        {
            var places = new Dictionary<object, Point>(ReferenceEqualityComparer.Instance);
            foreach (var row in list.GetRealizedContainers())
                if (row is { IsVisible: true, DataContext: { } item } && row.TranslatePoint(default, list) is { } at) places[item] = at;
            return places;
        }
    }

    // ── changing place ────────────────────────────────────────
    /// A control the layout has just moved goes there from where it was, by how far that is.
    public static void SlideFrom(Control c, Point by, TimeSpan? time = null)
    {
        if (Level != MotionLevel.Full || Math.Abs(by.X) + Math.Abs(by.Y) < 0.5) return;
        if (!CanMove(c) || ElementComposition.GetElementVisual(c) is not { } visual) return;
        Animate(visual, nameof(visual.Translation), new Vector3D(by.X, by.Y, 0), default, time ?? Base, Out);
    }

    /// Changes the layout and takes these from where they were to where it puts them.
    public static void Slide(Action change, TimeSpan time, params Control[] moved)
    {
        var was = moved.Select(Place).ToList();
        change();
        if (Level != MotionLevel.Full || moved.Length == 0) return;
        AfterLayout(moved[0], () =>
        {
            for (var i = 0; i < moved.Length; i++)
                if (was[i] is { } from && Place(moved[i]) is { } at) SlideFrom(moved[i], from - at, time);
        });

        static Point? Place(Control c) => CanMove(c) && TopLevel.GetTopLevel(c) is { } top ? c.TranslatePoint(default, top) : null;
    }

    static void FollowRoom(Control c) => Dispatcher.UIThread.Post(() =>
    {
        // posted: the first place it gets is not a move
        if (!c.IsAttachedToVisualTree() || ElementComposition.GetElementVisual(c) is not { } visual) return;
        if (Level != MotionLevel.Full)
        {
            visual.ImplicitAnimations = null;
            return;
        }
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        move.Target = nameof(visual.Offset);
        move.InsertExpressionKeyFrame(1f, "this.FinalValue", Out);
        move.Duration = Base;
        var all = visual.Compositor.CreateImplicitAnimationCollection();
        all[nameof(visual.Offset)] = move;
        visual.ImplicitAnimations = all;
    }, DispatcherPriority.Background);

    // ── scrolling ─────────────────────────────────────────────
    /// Scrolls there in sight, unless the user scrolls meanwhile.
    public static void ScrollTo(ScrollViewer scroll, double y)
    {
        y = Math.Clamp(y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
        var from = scroll.Offset.Y;
        // further than a screen, the way there says nothing
        if (Level != MotionLevel.Full || !CanMove(scroll) || Math.Abs(y - from) > scroll.Viewport.Height || TopLevel.GetTopLevel(scroll) is not { } top)
        {
            scroll.Offset = scroll.Offset.WithY(y);
            return;
        }
        TimeSpan? start = null;
        var set = from;
        top.RequestAnimationFrame(Frame);

        void Frame(TimeSpan now)
        {
            if (Math.Abs(scroll.Offset.Y - set) > 1) return; // someone else's scroll
            start ??= now;
            var part = Math.Min(1, (now - start.Value) / Slow);
            scroll.Offset = scroll.Offset.WithY(from + (y - from) * Through.Ease(part));
            set = scroll.Offset.Y;
            if (part < 1) top.RequestAnimationFrame(Frame);
        }
    }

    // ── the compositor ────────────────────────────────────────
    /// from null: from wherever it is now, in the middle of another movement too.
    static void Animate(CompositionVisual visual, string property, float? from, float to, TimeSpan time, Easing curve, TimeSpan delay = default)
    {
        var move = visual.Compositor.CreateScalarKeyFrameAnimation();
        if (from is { } start) move.InsertKeyFrame(0f, start);
        move.InsertKeyFrame(1f, to, curve);
        Start(visual, property, move, time, delay);
    }

    static void Animate(CompositionVisual visual, string property, Vector3D? from, Vector3D to, TimeSpan time, Easing curve, TimeSpan delay = default)
    {
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        if (from is { } start) move.InsertKeyFrame(0f, start);
        move.InsertKeyFrame(1f, to, curve);
        Start(visual, property, move, time, delay);
    }

    static void Start(CompositionVisual visual, string property, KeyFrameAnimation move, TimeSpan time, TimeSpan delay)
    {
        move.Duration = time;
        move.DelayTime = delay;
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation(property, move);
    }

    /// Grows from its middle, which is known once it has a size.
    static void Center(Control c, CompositionVisual visual)
    {
        if (c.Bounds.Width > 0) Set();
        else AfterLayout(c, Set);

        void Set() => visual.CenterPoint = new Vector3D(c.Bounds.Width / 2, c.Bounds.Height / 2, 0);
    }

    /// Once the layout in progress is done and before it is drawn.
    static void AfterLayout(Control c, Action then) => AfterLayout(c, () =>
    {
        then();
        return true;
    });

    /// The same, after each layout until it says it is done.
    static void AfterLayout(Control c, Func<bool> then)
    {
        EventHandler? done = null;
        c.LayoutUpdated += done = (_, _) =>
        {
            if (then()) c.LayoutUpdated -= done;
        };
        c.InvalidateArrange();
    }

    sealed class Nothing : IDisposable
    {
        public void Dispose() { }
    }

    sealed class KeepLast : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null or "" ? BindingOperations.DoNothing : value;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
    }
}
