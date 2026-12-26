namespace BijouHub.Services;

// How big the text on a widget can be: 1 is as designed.
public static class WidgetText
{
    public static readonly double[] Sizes = { 0.85, 1, 1.15, 1.3, 1.5, 1.75, 2, 2.3, 2.6 };

    public static double Bigger(double size) => Sizes.FirstOrDefault(s => s > size + 0.01, Sizes[^1]);
    public static double Smaller(double size) => Sizes.LastOrDefault(s => s < size - 0.01, Sizes[0]);

    // Whatever a settings file says, something that can be read.
    public static double Valid(double size) => double.IsFinite(size) && size > 0 ? Math.Clamp(size, Sizes[0], Sizes[^1]) : 1;
}
