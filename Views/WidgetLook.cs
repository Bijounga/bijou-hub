using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using BijouHub.Services;

namespace BijouHub.Views;

// What the task and notes widgets share: an edge without the strip Windows leaves along the top of a
// window that can be resized, and text that's as big as you want it.
public static class WidgetLook
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    private const int CornerPreference = 33;

    public static void CleanEdge(Window window)
    {
        // The window draws right up to its edge; the outer 6 pixels still resize it.
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        window.SourceInitialized += (_, _) =>
        {
            var round = 2;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, CornerPreference, ref round, sizeof(int)); // Windows 10 has none, and says so
        };
    }

    // A− and A+ in the header; also Ctrl with the wheel, + and −, and Ctrl+0 for the size it came with.
    public static void TextSize(Window window, Button smaller, Button bigger, double start, Action<double> apply, Action<double> save)
    {
        var size = 1.0;
        void Show(double to)
        {
            size = to;
            apply(size);
            smaller.IsEnabled = WidgetText.Smaller(size) < size;
            bigger.IsEnabled = WidgetText.Bigger(size) > size;
            smaller.Opacity = smaller.IsEnabled ? 1 : 0.35;
            bigger.Opacity = bigger.IsEnabled ? 1 : 0.35;
        }
        void Set(double to)
        {
            if (to == size) return;
            Show(to);
            save(to);
        }
        Show(WidgetText.Valid(start));
        smaller.Click += (_, _) => Set(WidgetText.Smaller(size));
        bigger.Click += (_, _) => Set(WidgetText.Bigger(size));
        window.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            Set(e.Delta > 0 ? WidgetText.Bigger(size) : WidgetText.Smaller(size));
            e.Handled = true;
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if ((Keyboard.Modifiers & ~ModifierKeys.Shift) != ModifierKeys.Control) return;
            double? to = e.Key switch
            {
                Key.OemPlus or Key.Add => WidgetText.Bigger(size),
                Key.OemMinus or Key.Subtract => WidgetText.Smaller(size),
                Key.D0 or Key.NumPad0 => 1,
                _ => null
            };
            if (to is not { } chosen) return;
            Set(chosen);
            e.Handled = true;
        };
    }
}
