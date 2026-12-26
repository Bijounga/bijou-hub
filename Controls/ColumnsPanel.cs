using System.Windows;
using System.Windows.Controls;

namespace BijouHub.Controls;

// Tiles in as many equal columns as there's room for, each tile going under whichever column is shortest
// so far, so tiles of different heights leave no holes. Narrow, it's one column.
public sealed class ColumnsPanel : Panel
{
    public static readonly DependencyProperty LeastProperty = DependencyProperty.Register(nameof(Least), typeof(double), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(380.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(ColumnsPanel),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    // The narrowest a column gets before there's one less of them.
    public double Least { get => (double)GetValue(LeastProperty); set => SetValue(LeastProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    private (int Columns, double Width) Shape(double width)
    {
        var shown = InternalChildren.Cast<UIElement>().Count(c => c.Visibility != Visibility.Collapsed);
        if (double.IsInfinity(width)) width = Least;
        var columns = Math.Max(1, Math.Min(shown, (int)((width + Gap) / (Least + Gap))));
        return (columns, Math.Max(0, (width + Gap) / columns - Gap));
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, width) = Shape(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(width, double.PositiveInfinity));
        return new Size(double.IsInfinity(available.Width) ? width : available.Width, Place(columns, width, arrange: false));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, width) = Shape(final.Width);
        Place(columns, width, arrange: true);
        return final;
    }

    private double Place(int columns, double width, bool arrange)
    {
        var tall = new double[columns];
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var at = 0;
            for (var i = 1; i < columns; i++) if (tall[i] < tall[at] - 0.5) at = i;
            var top = tall[at] == 0 ? 0 : tall[at] + Gap;
            if (arrange) child.Arrange(new Rect(at * (width + Gap), top, width, child.DesiredSize.Height));
            tall[at] = top + child.DesiredSize.Height;
        }
        return tall.Max();
    }
}
