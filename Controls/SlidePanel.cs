using System.Windows;
using System.Windows.Controls;
using BijouHub.Services;

namespace BijouHub.Controls;

// A list whose rows slide to their new places when one comes, goes or moves, and where a new row fades
// in. It goes by what a row is about (its data, or its Tag), so a list that's drawn again from scratch
// still slides. Nothing plays the first time, when the width changes, or when the whole list is replaced.
public sealed class SlidePanel : StackPanel
{
    private readonly Dictionary<object, double> _tops = new();
    private double _width = -1;

    private static object KeyOf(UIElement child) => child switch
    {
        ListBoxItem { DataContext: { } data } => data,
        ContentPresenter { DataContext: { } data } => data,
        FrameworkElement { Tag: { } tag } => tag,
        _ => child
    };

    // Where rows were last seen, when something else had moved them about (a drag). The next arranging starts from there.
    public void SeenAt(IEnumerable<(object Key, double Top)> rows)
    {
        foreach (var (key, top) in rows) _tops[key] = top;
    }

    protected override Size ArrangeOverride(Size arranged)
    {
        var size = base.ArrangeOverride(arranged);
        var play = Motion.On && IsVisible && _tops.Count > 0 && Math.Abs(_width - size.Width) < 0.5;
        _width = size.Width;

        double top = 0;
        var now = new List<(FrameworkElement Row, object Key, double Top)>();
        foreach (UIElement child in InternalChildren)
        {
            if (child is FrameworkElement row && child.Visibility != Visibility.Collapsed) now.Add((row, KeyOf(child), top));
            top += child.DesiredSize.Height;
        }

        if (play)
        {
            var fresh = now.Where(n => !_tops.ContainsKey(n.Key)).ToList();
            if (fresh.Count < now.Count) // or it's another list altogether
                foreach (var (row, key, at) in now)
                {
                    if (_tops.TryGetValue(key, out var was))
                    {
                        if (Math.Abs(was - at) < 0.5) continue; // staying, or still on its way here
                        var off = was + Motion.Offset(row).Y - at; // from where it's seen now
                        if (Math.Abs(off) < 900) Motion.SlideFrom(row, 0, off);
                    }
                    else if (fresh.Count <= 3) Motion.Rise(row, 6, Motion.Short);
                }
        }

        _tops.Clear();
        foreach (var (_, key, at) in now) _tops[key] = at;
        return size;
    }
}
