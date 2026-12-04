using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace BijouHub.Droid;

// The few building blocks the screens are made of, in the PC app's dark colors.
public static class Ui
{
    public static readonly Color Back = Color.ParseColor("#0B0C0E");
    public static readonly Color Card = Color.ParseColor("#15161A");
    public static readonly Color Ink = Color.ParseColor("#ECEEF1");
    public static readonly Color Muted = Color.ParseColor("#8C929C");
    public static readonly Color Accent = Color.ParseColor("#4FD1C5");

    public static int Dp(Context context, float value) => (int)(value * context.Resources!.DisplayMetrics!.Density + 0.5f);

    public static TextView Text(Context context, string text, float size, Color color, bool bold = false)
    {
        var view = new TextView(context) { Text = text, TextSize = size };
        view.SetTextColor(color);
        if (bold) view.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        return view;
    }

    public static TextView Label(Context context, string text)
    {
        var view = Text(context, text, 12, Muted, bold: true);
        view.SetPadding(0, Dp(context, 18), 0, Dp(context, 8));
        return view;
    }

    public static LinearLayout Column(Context context) => new(context) { Orientation = Orientation.Vertical };

    public static LinearLayout CardBox(Context context)
    {
        var card = Column(context);
        var shape = new GradientDrawable();
        shape.SetColor(Card);
        shape.SetCornerRadius(Dp(context, 14));
        card.Background = shape;
        var pad = Dp(context, 16);
        card.SetPadding(pad, pad, pad, pad);
        card.LayoutParameters = Wide(context, bottom: 12);
        return card;
    }

    public static LinearLayout.LayoutParams Wide(Context context, int bottom = 0) =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(context, bottom) };

    public static Button Button(Context context, string text, bool primary = false)
    {
        var button = new Button(context) { Text = text };
        button.SetAllCaps(false);
        var shape = new GradientDrawable();
        shape.SetColor(primary ? Accent : Card);
        shape.SetCornerRadius(Dp(context, 14));
        button.Background = shape;
        button.SetTextColor(primary ? Back : Ink);
        button.SetMinHeight(Dp(context, 52));
        return button;
    }

    public static ProgressBar Progress(Context context, double fraction)
    {
        var bar = new ProgressBar(context, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 1000,
            Progress = (int)(Math.Clamp(fraction, 0, 1) * 1000)
        };
        bar.ProgressTintList = Android.Content.Res.ColorStateList.ValueOf(Accent);
        bar.LayoutParameters = Wide(context);
        return bar;
    }
}
