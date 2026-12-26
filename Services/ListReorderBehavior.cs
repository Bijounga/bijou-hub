using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BijouHub.Controls;

namespace BijouHub.Services;

// Dragging a row of a list to another place: the row follows the pointer, the others make room for it,
// and letting go puts it there. Near an edge the page scrolls along. Esc puts it back.
public static class ListReorderBehavior
{
    // The row being dragged, for its look.
    public static readonly DependencyProperty DraggedProperty = DependencyProperty.RegisterAttached("Dragged", typeof(bool), typeof(ListReorderBehavior), new PropertyMetadata(false));
    public static bool GetDragged(DependencyObject on) => (bool)on.GetValue(DraggedProperty);
    public static void SetDragged(DependencyObject on, bool value) => on.SetValue(DraggedProperty, value);

    // Where the pointer is, and whether its button is down. Checks put their own here.
    private static Func<IInputElement, Point> _pointer = Mouse.GetPosition;
    private static Func<bool> _held = () => Mouse.LeftButton == MouseButtonState.Pressed;
    private static Func<ListBox, bool> _hold = list => list.CaptureMouse();

    private sealed record Row(ListBoxItem Box, object Item, double Top, double Height);

    public static void Enable<T>(ListBox listBox, ObservableCollection<T> items) where T : class
    {
        Point? pressed = null;
        T? armed = null;
        List<Row>? rows = null; // while something's being dragged
        var (from, to, grab) = (0, 0, 0.0);
        ScrollViewer? page = null;
        var scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };

        void Follow()
        {
            if (rows == null) return;
            var dragged = rows[from];
            var last = rows[^1];
            var top = Math.Clamp(_pointer(listBox).Y - grab, 0, Math.Max(0, last.Top + last.Height - dragged.Height));
            Motion.Hold(dragged.Box, top - dragged.Top);

            // Past another's middle with its front edge, it has that one's place: a tall row gets to the ends as well.
            var now = from - rows.Take(from).Count(r => top < r.Top + r.Height / 2) + rows.Skip(from + 1).Count(r => top + dragged.Height > r.Top + r.Height / 2);
            if (now == to) return;
            to = now;
            for (var i = 0; i < rows.Count; i++)
                if (i != from) Motion.Glide(rows[i].Box, i > from && i <= to ? -dragged.Height : i < from && i >= to ? dragged.Height : 0);
        }

        void Start(Point at)
        {
            var found = listBox.Items.Cast<object>().Select(i => (Item: i, Box: listBox.ItemContainerGenerator.ContainerFromItem(i) as ListBoxItem)).Where(r => r.Box is { ActualHeight: > 0 })
                .Select(r => new Row(r.Box!, r.Item, r.Box!.TranslatePoint(new Point(0, -Motion.Offset(r.Box!).Y), listBox).Y, r.Box!.ActualHeight)).OrderBy(r => r.Top).ToList();
            from = to = found.FindIndex(r => r.Item == armed);
            if (from < 0 || found.Count < 2 || !_hold(listBox)) return;
            rows = found;
            grab = at.Y - rows[from].Top;
            Panel.SetZIndex(rows[from].Box, 1);
            SetDragged(rows[from].Box, true);
            listBox.Cursor = Cursors.SizeNS;
            page = Above<ScrollViewer>(listBox);
            scroll.Start();
            Follow();
        }

        // Lands where it is, or goes back. Either way the rows glide from where they're seen now.
        void Finish(bool land)
        {
            if (rows is not { } was) return;
            rows = null;
            scroll.Stop();
            listBox.ReleaseMouseCapture();
            listBox.ClearValue(FrameworkElement.CursorProperty);
            var dragged = was[from];
            SetDragged(dragged.Box, false);
            var panel = Above<SlidePanel>(dragged.Box);
            panel?.SeenAt(was.Select(r => (r.Item, r.Top + Motion.Offset(r.Box).Y)));
            foreach (var row in was) Motion.Hold(row.Box, 0);
            Motion.After(260, () => dragged.Box.ClearValue(Panel.ZIndexProperty));
            if (land && to != from && dragged.Item is T item && was[to].Item is T other && items.IndexOf(item) is var old and >= 0)
            {
                // Just before or after its new neighbour: there can be rows in between that this list doesn't show.
                var target = items.IndexOf(other);
                if (target >= 0) items.Move(old, target);
            }
            panel?.InvalidateArrange();
        }

        listBox.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = null;
            armed = null;
            if (rows != null || IsInteractive(e.OriginalSource as DependencyObject, listBox)) return;
            pressed = _pointer(listBox);
            armed = RowAt(listBox, pressed.Value)?.DataContext as T;
        };
        listBox.PreviewMouseMove += (_, e) =>
        {
            if (rows != null)
            {
                Follow();
                return;
            }
            if (!_held() || pressed is not { } start || armed == null) return;
            var at = _pointer(listBox);
            if (Math.Abs(at.Y - start.Y) < 5 && Math.Abs(at.X - start.X) < 8) return;
            Start(start);
            pressed = null;
            armed = null;
        };
        listBox.PreviewMouseLeftButtonUp += (_, e) =>
        {
            pressed = null;
            armed = null;
            if (rows == null) return;
            Finish(land: true);
            e.Handled = true;
        };
        listBox.LostMouseCapture += (_, _) => Finish(land: false);
        listBox.Loaded += (_, _) =>
        {
            if (Window.GetWindow(listBox) is not { } window) return;
            window.PreviewKeyDown -= Escape;
            window.PreviewKeyDown += Escape;
        };
        void Escape(object sender, KeyEventArgs e)
        {
            if (rows == null || e.Key != Key.Escape) return;
            Finish(land: false);
            e.Handled = true;
        }
        scroll.Tick += (_, _) =>
        {
            if (rows == null || page == null) return;
            var y = _pointer(page).Y;
            var by = y < 44 ? (y - 44) / 3 : y > page.ActualHeight - 44 ? (y - page.ActualHeight + 44) / 3 : 0;
            if (by == 0) return;
            page.ScrollToVerticalOffset(page.VerticalOffset + Math.Clamp(by, -18, 18));
            page.UpdateLayout();
            Follow();
        };
    }

    private static TElement? Above<TElement>(DependencyObject? element) where TElement : DependencyObject
    {
        for (var at = element == null ? null : VisualTreeHelper.GetParent(element); at != null; at = VisualTreeHelper.GetParent(at))
            if (at is TElement hit) return hit;
        return null;
    }

    private static bool IsInteractive(DependencyObject? element, ListBox listBox)
    {
        for (; element != null && element != listBox; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is TextBoxBase or ButtonBase or ComboBox) return true;
        return false;
    }

    private static ListBoxItem? RowAt(ListBox listBox, Point p)
    {
        var element = listBox.InputHitTest(p) as DependencyObject;
        while (element is not null and not ListBoxItem) element = VisualTreeHelper.GetParent(element);
        return element as ListBoxItem;
    }
}
