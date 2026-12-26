using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BijouHub.Services;

// How things move, in one place: the same few lengths, always easing out, and nothing at all when
// Windows is set to show no animations. Everything here is for show: what's saved never waits for it,
// and starting a new move takes over from one that's still going.
public static class Motion
{
    public const int Quick = 100;  // answers to the pointer
    public const int Short = 170;  // a row arriving, a gap closing
    public const int Medium = 240; // a page, a tile
    public const int Long = 420;   // a ring or a bar filling

    public static bool On => SystemParameters.ClientAreaAnimation;

    private static readonly IEasingFunction Out = Freeze(new QuinticEase { EasingMode = EasingMode.EaseOut });

    private static T Freeze<T>(T it) where T : Freezable { it.Freeze(); return it; }

    // Once, as the app starts: a box you tick yourself answers with a small pop. Ticks set by the app don't.
    public static void Start() => EventManager.RegisterClassHandler(typeof(CheckBox), ToggleButton.CheckedEvent, new RoutedEventHandler((sender, _) =>
    {
        if (sender is CheckBox { IsLoaded: true } box && (box.IsMouseOver || box.IsKeyboardFocused) && box.Template?.FindName("Check", box) is FrameworkElement tick) Pop(tick, 1.35);
    }));

    // ---------- Arriving ----------

    // Fades in while rising the last few pixels into place.
    public static void Rise(FrameworkElement element, double from = 10, int ms = Medium, int delay = 0)
    {
        if (!On)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }
        Shift(element)?.BeginAnimation(TranslateTransform.YProperty, Play(from, 0, ms, delay));
        element.BeginAnimation(UIElement.OpacityProperty, Play(0, 1, ms, delay));
    }

    // One value to another, after waiting its turn at the first.
    private static AnimationTimeline Play(double from, double to, int ms, int delay)
    {
        var play = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        play.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) play.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        play.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + ms)), Out));
        return play;
    }

    // The first few one after another, the rest together with the last of them: a long page isn't a long wait.
    public static void RiseAll(IEnumerable<FrameworkElement> elements, double from = 12, int step = 35, int most = 6, int ms = Medium)
    {
        var i = 0;
        foreach (var element in elements.Where(e => e.Visibility == Visibility.Visible)) Rise(element, from, ms, Math.Min(i++, most) * step);
    }

    public static void Fade(UIElement element, double from = 0, int ms = Short)
    {
        if (!On) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, element.Opacity, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
    }

    // ---------- Moving ----------

    // From where it was (this far off) to where it is.
    public static void SlideFrom(FrameworkElement element, double x, double y, int ms = Short)
    {
        if (!On || Shift(element) is not { } shift) return;
        if (Math.Abs(x) > 0.5) shift.BeginAnimation(TranslateTransform.XProperty, Play(x, 0, ms, 0));
        if (Math.Abs(y) > 0.5) shift.BeginAnimation(TranslateTransform.YProperty, Play(y, 0, ms, 0));
    }

    // Drawn this far down from its place, until told otherwise: at once, or by gliding there.
    public static void Hold(FrameworkElement element, double at, bool across = false)
    {
        if (Shift(element) is not { } shift) return;
        var way = across ? TranslateTransform.XProperty : TranslateTransform.YProperty;
        shift.BeginAnimation(way, null);
        shift.SetValue(way, at);
    }

    public static void Glide(FrameworkElement element, double to, int ms = Short, bool across = false)
    {
        if (Shift(element) is not { } shift) return;
        if (On) shift.BeginAnimation(across ? TranslateTransform.XProperty : TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out });
        else Hold(element, to, across);
    }

    // An arrow leaning the way it goes.
    public static void Nudge(FrameworkElement element, double x)
    {
        if (On) Shift(element)?.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(Short)) { EasingFunction = Out });
    }

    // Where it's drawn right now, apart from where it's laid out: part of a slide that's still going.
    public static Vector Offset(FrameworkElement element) => element.RenderTransform is TranslateTransform t ? new Vector(t.X, t.Y) : default;

    // Slides and stretches the highlight behind a row of tabs (or a list) over to the one that's picked.
    public static void MoveTo(FrameworkElement highlight, FrameworkElement target, FrameworkElement within, bool across)
    {
        if (!target.IsVisible || target.ActualWidth == 0 || !target.IsDescendantOf(within)) return;
        var at = target.TranslatePoint(new Point(0, 0), within);
        var shift = Shift(highlight)!;
        var first = highlight.Visibility != Visibility.Visible;
        highlight.Visibility = Visibility.Visible;
        void Go(IAnimatable on, DependencyProperty property, double now, double to)
        {
            if (first || !On) { on.BeginAnimation(property, null); ((DependencyObject)on).SetValue(property, to); }
            else if (Math.Abs(now - to) > 0.5) on.BeginAnimation(property, new DoubleAnimation(now, to, TimeSpan.FromMilliseconds(Medium)) { EasingFunction = Out });
        }
        if (across)
        {
            Go(shift, TranslateTransform.XProperty, shift.X, at.X);
            Go(highlight, FrameworkElement.WidthProperty, double.IsNaN(highlight.Width) ? target.ActualWidth : highlight.Width, target.ActualWidth);
        }
        else
        {
            Go(shift, TranslateTransform.YProperty, shift.Y, at.Y);
            Go(highlight, FrameworkElement.HeightProperty, double.IsNaN(highlight.Height) ? target.ActualHeight : highlight.Height, target.ActualHeight);
        }
    }

    // The element's own shift: made when it has no transform yet, left alone when it has another kind.
    private static TranslateTransform? Shift(FrameworkElement element)
    {
        if (element.RenderTransform is TranslateTransform { IsFrozen: false } has) return has;
        if (element.RenderTransform is { } other && other != Transform.Identity && !other.Value.IsIdentity) return null;
        var made = new TranslateTransform();
        element.RenderTransform = made;
        return made;
    }

    // ---------- Changing ----------

    // A number that runs up (or down) to its new value.
    public static void Count(TextBlock text, double from, double to, Func<double, string> say, int ms = Long)
    {
        if (!On || Math.Abs(from - to) < 0.5 || !text.IsVisible)
        {
            text.BeginAnimation(CountProperty, null);
            text.Text = say(to);
            return;
        }
        text.SetValue(SayProperty, say);
        var run = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out };
        run.Completed += (_, _) => text.Text = say(to);
        text.BeginAnimation(CountProperty, run);
    }

    private static readonly DependencyProperty SayProperty = DependencyProperty.RegisterAttached("Say", typeof(Func<double, string>), typeof(Motion));
    private static readonly DependencyProperty CountProperty = DependencyProperty.RegisterAttached("Count", typeof(double), typeof(Motion), new PropertyMetadata(0.0, (d, e) =>
    {
        if (d is TextBlock text && text.GetValue(SayProperty) is Func<double, string> say && text.HasAnimatedProperties) text.Text = say((double)e.NewValue);
    }));

    // A bar or a ring filling to a new amount.
    public static void Fill(IAnimatable on, DependencyProperty property, double to, int ms = Long, double? from = null)
    {
        if (!On)
        {
            on.BeginAnimation(property, null);
            ((DependencyObject)on).SetValue(property, to);
            return;
        }
        var fill = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out };
        if (from != null) fill.From = from;
        on.BeginAnimation(property, fill);
    }

    // A small bounce, for a tick.
    public static void Pop(FrameworkElement element, double size = 1.18)
    {
        if (!On) return;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is not ScaleTransform { IsFrozen: false } scale) element.RenderTransform = scale = new ScaleTransform();
        var pop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(size, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80)), Out));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), Out));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    // Opens a part of the page downwards, or shuts it. What's shown or not is settled at once; only the height plays.
    public static void Open(FrameworkElement body, bool open, int ms = Short)
    {
        var was = body.Visibility == Visibility.Visible;
        if (was == open) return;
        body.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
        if (!open || !On)
        {
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        body.Visibility = Visibility.Visible;
        body.UpdateLayout();
        var tall = body.ActualHeight;
        if (tall <= 0) return;
        Fade(body, 0, ms + 60);
        body.BeginAnimation(FrameworkElement.MaxHeightProperty, new DoubleAnimation(0, tall, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out, FillBehavior = FillBehavior.Stop });
    }

    public static void After(int ms, Action then)
    {
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        wait.Tick += (_, _) => { wait.Stop(); then(); };
        wait.Start();
    }

    // ---------- Answering the pointer (set in styles) ----------

    // A button that gives a little when it's pressed.
    public static readonly DependencyProperty PressProperty = DependencyProperty.RegisterAttached("Press", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
    {
        if (d is not ButtonBase button || e.NewValue is not true) return;
        button.PreviewMouseLeftButtonDown += (_, _) => Give(button, 0.965, 70);
        button.PreviewMouseLeftButtonUp += (_, _) => Give(button, 1, 200);
        button.MouseLeave += (_, _) => Give(button, 1, 200);
    }));
    public static void SetPress(DependencyObject on, bool value) => on.SetValue(PressProperty, value);
    public static bool GetPress(DependencyObject on) => (bool)on.GetValue(PressProperty);

    private static void Give(FrameworkElement element, double to, int ms)
    {
        if (!On) return;
        if (element.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
        {
            if (to == 1 || element.RenderTransform is { } other && other != Transform.Identity && !other.Value.IsIdentity) return;
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = scale = new ScaleTransform();
        }
        if (to == 1 && scale.ScaleX == 1) return;
        var give = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Out };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, give);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, give);
    }

    // A tile that lifts a touch under the pointer, to say it can be clicked.
    public static readonly DependencyProperty LiftProperty = DependencyProperty.RegisterAttached("Lift", typeof(double), typeof(Motion), new PropertyMetadata(0.0, (d, e) =>
    {
        if (d is not FrameworkElement tile || (double)e.NewValue <= 0 || (double)e.OldValue > 0) return;
        tile.MouseEnter += (_, _) => Raise(tile, -GetLift(tile));
        tile.MouseLeave += (_, _) => Raise(tile, 0);
    }));
    public static void SetLift(DependencyObject on, double value) => on.SetValue(LiftProperty, value);
    public static double GetLift(DependencyObject on) => (double)on.GetValue(LiftProperty);

    private static void Raise(FrameworkElement tile, double to)
    {
        if (!On || Shift(tile) is not { } shift) return;
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(to == 0 ? 220 : 140)) { EasingFunction = Out });
    }
}
