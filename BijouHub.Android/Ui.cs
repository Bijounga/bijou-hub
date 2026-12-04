using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace BijouHub.Droid;

// The few building blocks the screens are made of, dressed in whichever Look is chosen.
public static class Ui
{
    public static Color Ink => Look.Now.Ink;
    public static Color Muted => Look.Now.Muted;
    public static Color Accent => Look.Now.Accent;

    public static int Dp(Context context, float value) => (int)(value * context.Resources!.DisplayMetrics!.Density + 0.5f);

    private static Typeface Face(Context context, bool heading, bool bold)
    {
        if (!Look.Now.Nerv)
            return Typeface.Create(heading || bold ? "sans-serif-medium" : "sans-serif", TypefaceStyle.Normal)!;
        var font = heading ? Resource.Font.rajdhani : bold ? Resource.Font.plex_mono_bold : Resource.Font.plex_mono;
        return context.Resources!.GetFont(font);
    }

    // Plex Mono runs wide, so NERV body text is set a little smaller.
    private static float Body(float size) => Look.Now.Nerv ? size * 0.9f : size;

    public static void Type(TextView view, float size, Color color, bool bold = false)
    {
        view.TextSize = Body(size);
        view.SetTextColor(color);
        view.Typeface = Face(view.Context!, heading: false, bold);
    }

    public static TextView Text(Context context, string text, float size, Color color, bool bold = false)
    {
        var view = new TextView(context) { Text = text };
        Type(view, size, color, bold);
        return view;
    }

    // Titles and big numbers: Rajdhani in capitals for NERV.
    public static TextView Heading(Context context, string text, float size, Color color, bool caps = true)
    {
        var view = new TextView(context) { Text = text, TextSize = Look.Now.Nerv ? size * 1.1f : size };
        view.SetTextColor(color);
        view.Typeface = Face(context, heading: true, bold: true);
        if (Look.Now.Nerv && caps)
        {
            view.SetAllCaps(true);
            view.LetterSpacing = 0.04f;
        }
        return view;
    }

    // The name over a group of things.
    public static TextView Label(Context context, string text)
    {
        var look = Look.Now;
        var view = Heading(context, (look.Nerv ? "// " : "") + text, look.Nerv ? 14 : 12, look.Nerv ? look.Accent : look.Muted);
        view.LetterSpacing = look.Nerv ? 0.08f : 0.12f;
        view.SetPadding(Dp(context, 2), Dp(context, 20), 0, Dp(context, 8));
        return view;
    }

    public static LinearLayout Column(Context context) => new(context) { Orientation = Android.Widget.Orientation.Vertical };

    public static LinearLayout Row(Context context)
    {
        var row = new LinearLayout(context) { Orientation = Android.Widget.Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        return row;
    }

    // The panel look, on any view: children are clipped to it and NERV's ticks sit on top of them.
    public static void Frame(View view, bool ticks = true, bool selected = false)
    {
        var look = Look.Now;
        var context = view.Context!;
        view.Background = new Box(context, selected ? look.SelectedFill : look.Panel, Color.Transparent);
        view.Foreground = new Box(context, Color.Transparent, selected ? look.SelectedEdge : look.Edge, ticks);
        view.ClipToOutline = true;
    }

    public static LinearLayout CardBox(Context context)
    {
        var card = Column(context);
        Frame(card);
        var pad = Dp(context, 16);
        card.SetPadding(pad, pad, pad, pad);
        card.LayoutParameters = Wide(context, bottom: 10);
        return card;
    }

    public static LinearLayout.LayoutParams Wide(Context context, int bottom = 0) =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(context, bottom) };

    // A background that answers to a finger.
    public static Drawable Pressable(Drawable? content, Context context)
    {
        var accent = Look.Now.Accent;
        var wash = ColorStateList.ValueOf(Color.Argb(60, accent.R, accent.G, accent.B));
        return new RippleDrawable(wash, content, new Box(context, Color.White, Color.Transparent));
    }

    public static Button Button(Context context, string text, bool primary = false)
    {
        var look = Look.Now;
        var button = new Button(context) { Text = text };
        button.SetAllCaps(look.Nerv);
        button.Typeface = Face(context, heading: true, bold: true);
        button.TextSize = look.Nerv ? 17 : 15;
        var fill = primary ? (look.Nerv ? look.SelectedFill : look.Accent) : look.Panel;
        var edge = look.Nerv ? look.Accent : primary ? Color.Transparent : look.Edge;
        button.Background = Pressable(new Box(context, fill, edge, ticks: true), context);
        button.SetTextColor(primary && !look.Nerv ? look.OnAccent : look.Ink);
        button.StateListAnimator = null; // no drop shadow
        button.SetMinHeight(Dp(context, 50));
        button.SetMinimumHeight(Dp(context, 50));
        return button;
    }

    // One of a row of choices.
    public static Button Chip(Context context, string text, bool on)
    {
        var look = Look.Now;
        var chip = Button(context, text);
        chip.TextSize = look.Nerv ? 15 : 14;
        chip.Background = Pressable(new Box(context, on ? look.SelectedFill : look.Panel, on ? look.SelectedEdge : look.Edge, ticks: on), context);
        chip.SetTextColor(on ? look.Accent : look.Muted);
        chip.Selected = on;
        chip.SetMinHeight(Dp(context, 40));
        chip.SetMinimumHeight(Dp(context, 40));
        chip.SetMinWidth(0);
        chip.SetMinimumWidth(0);
        chip.SetPadding(Dp(context, 11), 0, Dp(context, 11), 0);
        return chip;
    }

    public static Drawable Icon(Context context, int resource, Color color, float size)
    {
        var icon = context.GetDrawable(resource)!.Mutate();
        icon.SetTint(color);
        icon.SetBounds(0, 0, Dp(context, size), Dp(context, size));
        return icon;
    }

    public static ImageView IconView(Context context, int resource, Color color, float size, string? says = null)
    {
        var view = new ImageView(context) { ContentDescription = says };
        view.SetScaleType(ImageView.ScaleType.Center);
        view.SetImageDrawable(new Sized(Icon(context, resource, color, size), Dp(context, size)));
        return view;
    }

    // An icon that's a button.
    public static ImageView IconButton(Context context, int resource, string says, Color color, float size = 22)
    {
        var view = IconView(context, resource, color, size, says);
        view.Clickable = true;
        view.Background = Pressable(null, context);
        return view;
    }

    // A line of text with an icon before it.
    public static TextView IconText(Context context, int resource, string text, float size, Color color)
    {
        var view = Text(context, text, size, color, bold: true);
        view.SetCompoundDrawables(Icon(context, resource, color, 18), null, null, null);
        view.CompoundDrawablePadding = Dp(context, 8);
        view.Gravity = GravityFlags.CenterVertical;
        view.SetMinHeight(Dp(context, 44));
        return view;
    }

    public static void Field(EditText box)
    {
        var look = Look.Now;
        var context = box.Context!;
        var states = new StateListDrawable();
        states.AddState(new[] { Android.Resource.Attribute.StateFocused }, new Box(context, look.Field, look.Accent, ticks: true));
        states.AddState(Array.Empty<int>(), new Box(context, look.Field, look.Edge));
        box.Background = states;
        Type(box, 15, look.Ink);
        box.SetHintTextColor(look.Muted);
        box.SetHighlightColor(Color.Argb(90, look.Accent.R, look.Accent.G, look.Accent.B));
        var cursor = new GradientDrawable();
        cursor.SetColor(look.Accent);
        cursor.SetSize(Dp(context, 2), Dp(context, 20));
        box.TextCursorDrawable = cursor;
        box.SetPadding(Dp(context, 14), Dp(context, 12), Dp(context, 14), Dp(context, 12));
    }

    public static void Ticks(CheckBox box)
    {
        var context = box.Context!;
        var states = new StateListDrawable();
        states.AddState(new[] { Android.Resource.Attribute.StateChecked }, new TickBox(context, on: true));
        states.AddState(Array.Empty<int>(), new TickBox(context, on: false));
        box.SetButtonDrawable(states);
        box.Background = null;
        box.SetPadding(Dp(context, 6), Dp(context, 6), 0, Dp(context, 6));
    }

    // An image view sizes itself by what the drawable says it is, not by its bounds.
    private sealed class Sized(Drawable inner, int size) : DrawableWrapper(inner)
    {
        public override int IntrinsicWidth => size;
        public override int IntrinsicHeight => size;
    }
}
