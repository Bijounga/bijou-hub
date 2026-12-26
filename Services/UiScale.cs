using System.Windows;
using System.Windows.Media;

namespace BijouHub.Services;

// How big everything's drawn. BijouHub was drawn for a window of about 1280 by 820; on a big screen that
// leaves small text in a lot of empty space, so a bigger window draws everything a step or two bigger
// (never more than a quarter). What the user picked with Ctrl + and Ctrl − comes on top.
public static class UiScale
{
    public const double Most = 1.25;

    public static double Current { get; private set; } = 1;

    // In steps, so dragging a window's edge doesn't make the text swim.
    public static double For(double width, double height)
    {
        var room = Math.Min(width / 1500, height / 900);
        return Math.Round(Math.Clamp(room, 1, Most) * 20) / 20;
    }

    public static void Set(double scale) => Current = scale;

    // Menus and tooltips are windows of their own, so they're told what size the window's drawn at.
    public static void ShowMenusAt(double scale)
    {
        var size = new ScaleTransform(scale, scale);
        size.Freeze();
        Application.Current.Resources["PopupScale"] = size;
    }

    private static readonly DependencyProperty FittedProperty = DependencyProperty.RegisterAttached("Fitted", typeof(bool), typeof(UiScale));

    // A dialog opens at the size the main window is drawn at.
    public static void Fit(Window dialog)
    {
        if ((bool)dialog.GetValue(FittedProperty) || dialog.Content is not FrameworkElement content) return;
        dialog.SetValue(FittedProperty, true);
        dialog.Loaded += (_, _) => Motion.Rise(content, 8, Motion.Short);
        if (Math.Abs(Current - 1) < 0.01) return;
        content.LayoutTransform = new ScaleTransform(Current, Current);
        var room = SystemParameters.WorkArea;
        if (!double.IsNaN(dialog.Width)) dialog.Width = Math.Min(dialog.Width * Current, room.Width * 0.95);
        if (!double.IsNaN(dialog.Height)) dialog.Height = Math.Min(dialog.Height * Current, room.Height * 0.95);
        dialog.MinWidth = Math.Min(dialog.MinWidth * Current, room.Width * 0.9);
        dialog.MinHeight = Math.Min(dialog.MinHeight * Current, room.Height * 0.9);
        if (!double.IsInfinity(dialog.MaxWidth)) dialog.MaxWidth *= Current;
        if (!double.IsInfinity(dialog.MaxHeight)) dialog.MaxHeight *= Current;
    }
}
