using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace BijouHub.Droid;

// The phone's two looks, taken from the PC themes of the same names (Themes/Midnight.xaml and
// Themes/NervClassic.xaml). Midnight is a quiet night sky with dark glass; NERV is the HUD, with
// square corners, tick marks, its own fonts and striped orange progress. The choice is the phone's own.
public sealed class Look
{
    public bool Nerv { get; private init; }
    public Color Back { get; private init; }
    public Color Panel { get; private init; } // opaque, so a swiped row hides what's under it
    public Color Edge { get; private init; }
    public Color Field { get; private init; }
    public Color Ink { get; private init; }
    public Color Muted { get; private init; }
    public Color Accent { get; private init; }
    public Color OnAccent { get; private init; }
    public Color Hazard { get; private init; }
    public Color Danger { get; private init; }
    public Color SelectedFill { get; private init; }
    public Color SelectedEdge { get; private init; }
    public float Radius { get; private init; } // dp

    private static Color C(string hex) => Color.ParseColor(hex);

    private static readonly Look MidnightLook = new()
    {
        Back = C("#080B12"), Panel = C("#14171F"), Edge = C("#262A33"), Field = C("#0F1116"),
        Ink = C("#ECE9E2"), Muted = C("#9A9DA6"), Accent = C("#4FD1C5"), OnAccent = C("#06120F"),
        Hazard = C("#F2A65A"), Danger = C("#E2665B"), SelectedFill = C("#244FD1C5"), SelectedEdge = C("#994FD1C5"),
        Radius = 12
    };

    // Muted is lighter than on the PC: small text on a phone outdoors needs it.
    private static readonly Look NervLook = new()
    {
        Nerv = true,
        Back = C("#030405"), Panel = C("#0C0F10"), Edge = C("#2E3B3D"), Field = C("#08090B"),
        Ink = C("#E8F6FA"), Muted = C("#7E9CA3"), Accent = C("#33E1FF"), OnAccent = C("#031014"),
        Hazard = C("#FF9A2E"), Danger = C("#FF3B30"), SelectedFill = C("#2E33E1FF"), SelectedEdge = C("#33E1FF"),
        Radius = 2
    };

    private static Look? _now;

    private static ISharedPreferences Settings(Context context) => context.GetSharedPreferences("look", FileCreationMode.Private)!;

    public static Look Now => _now ?? MidnightLook;

    public static Look Load(Context context) =>
        _now = Settings(context).GetString("theme", "") == "nerv" ? NervLook : MidnightLook;

    public static void Switch(Context context)
    {
        var next = Load(context).Nerv ? "midnight" : "nerv";
        Settings(context).Edit()!.PutString("theme", next)!.Commit();
        Load(context);
    }
}

// What the drawables below don't care about.
public abstract class Painted : Drawable
{
    protected readonly Paint Paint = new(PaintFlags.AntiAlias);

    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? filter) { }
    public override int Opacity => (int)Format.Translucent;
}

// A box: fill, hairline edge and, for NERV, accent tick marks on two opposite corners.
public sealed class Box(Context context, Color fill, Color edge, bool ticks = false, float? radius = null) : Painted
{
    private readonly float _density = context.Resources!.DisplayMetrics!.Density;
    private readonly float _radius = (radius ?? Look.Now.Radius) * context.Resources!.DisplayMetrics!.Density;
    private readonly Color _accent = Look.Now.Accent;

    public override void Draw(Canvas canvas)
    {
        var r = new RectF(Bounds);
        if (fill.A > 0)
        {
            Paint.SetStyle(Paint.Style.Fill);
            Paint.Color = fill;
            canvas.DrawRoundRect(r, _radius, _radius, Paint);
        }
        Paint.SetStyle(Paint.Style.Stroke);
        if (edge.A > 0)
        {
            Paint.StrokeWidth = _density;
            Paint.Color = edge;
            r.Inset(_density / 2, _density / 2);
            canvas.DrawRoundRect(r, _radius, _radius, Paint);
        }
        if (!ticks || !Look.Now.Nerv) return;
        Paint.Color = _accent;
        Paint.StrokeWidth = 2 * _density;
        float l = Bounds.Left + _density, t = Bounds.Top + _density, right = Bounds.Right - _density, b = Bounds.Bottom - _density;
        var len = 9 * _density;
        canvas.DrawLine(l - _density, t, l + len, t, Paint);
        canvas.DrawLine(l, t, l, t + len, Paint);
        canvas.DrawLine(right + _density, b, right - len, b, Paint);
        canvas.DrawLine(right, b, right, b - len, Paint);
    }

    public override void GetOutline(Outline outline) => outline.SetRoundRect(Bounds, _radius);
}

// Behind everything. Midnight: stars over a teal aurora. NERV: black with a faint survey grid.
public sealed class Backdrop(Context context) : Painted
{
    private readonly float _density = context.Resources!.DisplayMetrics!.Density;

    public override void Draw(Canvas canvas)
    {
        var look = Look.Now;
        float w = Bounds.Width(), h = Bounds.Height();
        canvas.DrawColor(look.Back);
        Paint.SetStyle(Paint.Style.Fill);

        if (look.Nerv)
        {
            Paint.Color = Color.ParseColor("#0D33E1FF");
            var step = 32 * _density;
            for (var x = step; x < w; x += step) canvas.DrawRect(x, 0, x + 1, h, Paint);
            for (var y = step; y < h; y += step) canvas.DrawRect(0, y, w, y + 1, Paint);
            return;
        }

        Glow(canvas, w * 0.05f, h * 1.02f, h * 0.48f, "#8C2A6470");
        Glow(canvas, w * 0.75f, h * 0.98f, h * 0.36f, "#66243A66");
        Glow(canvas, w * 0.95f, h * 0.06f, h * 0.22f, "#1FA6B4D0");

        var random = new System.Random(7); // the same sky every time
        for (var i = 0; i < 170; i++)
        {
            var x = (float)random.NextDouble() * w;
            var y = (float)random.NextDouble() * h * 0.8f;
            Paint.Color = Color.Argb(random.Next(28, 120), 220, 232, 255);
            canvas.DrawCircle(x, y, (0.35f + (float)random.NextDouble() * 0.55f) * _density, Paint);
        }
    }

    private void Glow(Canvas canvas, float x, float y, float radius, string color)
    {
        var from = Color.ParseColor(color);
        var to = Color.Argb(0, from.R, from.G, from.B);
        using var shader = new RadialGradient(x, y, radius, from, to, Shader.TileMode.Clamp!);
        Paint.Color = Color.White;
        Paint.SetShader(shader);
        canvas.DrawCircle(x, y, radius, Paint);
        Paint.SetShader(null);
    }
}

// A progress bar. Midnight: a slim teal-to-blue pill. NERV: the orange hazard stripes.
public sealed class ProgressLine : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly float _fraction;
    private float _shown;

    public ProgressLine(Context context, double fraction, bool sweep) : base(context)
    {
        _fraction = (float)Math.Clamp(fraction, 0, 1);
        _shown = _fraction;
        ContentDescription = $"{_fraction:P0} done";
        if (!sweep) return;
        _shown = 0;
        var run = Android.Animation.ValueAnimator.OfFloat(0f, _fraction)!;
        run.SetDuration(550);
        run.SetInterpolator(new Android.Views.Animations.DecelerateInterpolator(2));
        run.Update += (_, e) =>
        {
            _shown = (float)e.Animation!.AnimatedValue!;
            Invalidate();
        };
        run.Start();
    }

    protected override void OnMeasure(int widthSpec, int heightSpec) =>
        SetMeasuredDimension(MeasureSpec.GetSize(widthSpec), Ui.Dp(Context!, Look.Now.Nerv ? 9 : 6));

    protected override void OnDraw(Canvas canvas)
    {
        var look = Look.Now;
        float w = Width, h = Height, radius = look.Nerv ? 0 : h / 2;
        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = look.Nerv ? Color.ParseColor("#1B2224") : Color.ParseColor("#2A2F3A");
        canvas.DrawRoundRect(0, 0, w, h, radius, radius, _paint);
        var fill = w * _shown;
        if (fill <= 0) return;

        if (!look.Nerv)
        {
            using var shader = new LinearGradient(0, 0, w, 0, look.Accent, Color.ParseColor("#3C9EC8"), Shader.TileMode.Clamp!);
            _paint.Color = Color.White;
            _paint.SetShader(shader);
            canvas.DrawRoundRect(0, 0, Math.Max(fill, h), h, radius, radius, _paint);
            _paint.SetShader(null);
            return;
        }

        canvas.Save();
        canvas.ClipRect(0, 0, fill, h);
        _paint.Color = look.Hazard;
        canvas.DrawRect(0, 0, fill, h, _paint);
        _paint.Color = Color.ParseColor("#59000000");
        var step = h * 1.1f;
        for (var x = -h; x < fill; x += step)
        {
            using var stripe = new Path();
            stripe.MoveTo(x, h);
            stripe.LineTo(x + h, 0);
            stripe.LineTo(x + h + step * 0.42f, 0);
            stripe.LineTo(x + step * 0.42f, h);
            stripe.Close();
            canvas.DrawPath(stripe, _paint);
        }
        canvas.Restore();
    }
}

// The tick box: square and sharp for NERV, rounded for Midnight.
public sealed class TickBox(Context context, bool on) : Painted
{
    private readonly float _d = context.Resources!.DisplayMetrics!.Density;

    public override int IntrinsicWidth => (int)(34 * _d);
    public override int IntrinsicHeight => (int)(22 * _d);

    public override void Draw(Canvas canvas)
    {
        var look = Look.Now;
        float x = Bounds.Left + 2 * _d, y = Bounds.CenterY() - 11 * _d, size = 22 * _d, radius = (look.Nerv ? 1 : 6) * _d;
        var r = new RectF(x, y, x + size, y + size);
        Paint.SetStyle(Paint.Style.Fill);
        Paint.Color = on ? look.Accent : look.Field;
        canvas.DrawRoundRect(r, radius, radius, Paint);
        Paint.SetStyle(Paint.Style.Stroke);
        Paint.StrokeWidth = 1.6f * _d;
        if (!on)
        {
            Paint.Color = look.Nerv ? look.Accent : Color.ParseColor("#4A505D");
            r.Inset(0.8f * _d, 0.8f * _d);
            canvas.DrawRoundRect(r, radius, radius, Paint);
            return;
        }
        Paint.Color = look.OnAccent;
        Paint.StrokeWidth = 2.4f * _d;
        Paint.StrokeCap = Paint.Cap.Round;
        using var mark = new Path();
        mark.MoveTo(x + size * 0.24f, y + size * 0.52f);
        mark.LineTo(x + size * 0.43f, y + size * 0.70f);
        mark.LineTo(x + size * 0.77f, y + size * 0.32f);
        canvas.DrawPath(mark, Paint);
    }
}
