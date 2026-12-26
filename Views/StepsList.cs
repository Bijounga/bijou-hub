using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Views;

// A video's steps, to write and rearrange. Parts with their steps under them, each part with a box at its end to
// add to it, and the part being looked at pinned to the top. A row is dragged by its grip: it comes along with the
// pointer, the others make room, and near an edge the list scrolls. The changing itself is Services.StepEdits.
public sealed class StepsList : UserControl
{
    private const double Indent = 26;
    private const double Line = 32;             // a row with one line of words; everything on it is centered on that line
    private const double EdgeZone = 56;         // from here on, dragging scrolls
    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(150);

    private enum Kind { Part, Step, Loose, Add, End }

    // A row on screen: a part's heading, a step in it, a step on its own, or a box to add to a part.
    private sealed class Row
    {
        public required Kind Kind { get; init; }
        public Goal? Goal { get; init; }        // what it shows
        public Goal? Part { get; init; }        // the part it's in
        public required Border Face { get; init; }
        public TextBox? Name { get; init; }
        public TranslateTransform Shift { get; } = new();
        public double ShiftTo;
    }

    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, CanContentScroll = false };
    private readonly StackPanel _host = new() { Margin = new Thickness(0, 0, 10, 12) };
    private readonly Border _pinned = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 18, 0) };
    private readonly List<Row> _rows = new();
    private readonly Dictionary<Goal, TextBox> _shares = new();
    private readonly Dictionary<Goal, TextBlock> _counts = new();
    private readonly HashSet<string> _folded = new();
    private readonly HashSet<string> _empty = new();    // parts with nothing in them yet, so they still look like one
    private ObservableCollection<Goal> _steps = new();
    private readonly Dictionary<Goal, string> _drafts = new(); // typed in a section's add box, not entered yet
    private bool _hideDone;
    private Goal? _pinnedPart;

    public event Action? Changed;               // anything: a word, a tick, the order
    public event Action<string>? Removed;       // what went; Undo() brings it back

    public StepsList()
    {
        Focusable = false;
        FocusVisualStyle = null;
        _hold = CaptureMouse;
        _scroll.Content = _host;
        Themed(_pinned, Border.BackgroundProperty, "BgBrush");
        Content = new Grid { Children = { _scroll, _pinned } };
        _scroll.ScrollChanged += (_, _) => Pin();
        _edge.Tick += (_, _) => ScrollAtEdge();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _drag == null) return;
            EndDrag(keep: false);
            e.Handled = true;
        };
    }

    public void Load(ObservableCollection<Goal> steps, bool hideDone)
    {
        _steps = steps;
        _hideDone = hideDone;
        // A part that's finished starts folded, while there's another to work on.
        if (steps.Any(p => p.Completion < 1)) foreach (var part in steps.Where(p => p.SubGoals.Count > 0 && p.SubGoals.All(s => s.IsComplete))) _folded.Add(part.Id);
        Draw();
    }

    public bool HideDone
    {
        get => _hideDone;
        set { _hideDone = value; Draw(); }
    }

    public (int Done, int Total) Progress()
    {
        var all = _steps.SelectMany(s => s.SubGoals.Count > 0 ? s.SubGoals.AsEnumerable() : IsPart(s) ? Enumerable.Empty<Goal>() : new[] { s }).ToList();
        return (all.Count(s => s.IsComplete), all.Count);
    }

    public double Completion => _steps.Sum(s => s.Weight / 100 * s.Completion);
    public bool HasParts => _steps.Any(IsPart);
    public bool AllFolded => _steps.Where(IsPart).All(p => _folded.Contains(p.Id));

    public void FoldAll(bool fold)
    {
        foreach (var part in _steps.Where(IsPart))
            if (fold) _folded.Add(part.Id);
            else _folded.Remove(part.Id);
        Draw();
    }

    private bool IsPart(Goal goal) => goal.SubGoals.Count > 0 || _empty.Contains(goal.Id);
    private static bool Blank(Goal goal) => string.IsNullOrWhiteSpace(goal.Name);
    private ObservableCollection<Goal> ListOf(Goal? part) => part?.SubGoals ?? _steps;
    private Goal? PartOf(Goal step) => _steps.Contains(step) ? null : _steps.FirstOrDefault(p => p.SubGoals.Contains(step));

    // ---------- Drawing ----------

    private static void Themed(FrameworkElement element, DependencyProperty property, string key) => element.SetResourceReference(property, key);

    private static TextBlock Glyph(string code, double size, string brush = "MutedTextBrush")
    {
        var glyph = new TextBlock { Text = code, FontSize = size };
        Themed(glyph, StyleProperty, "IconGlyph");
        Themed(glyph, TextBlock.ForegroundProperty, brush);
        return glyph;
    }

    private static TextBlock Words(string text, double size, string brush = "MutedTextBrush")
    {
        var words = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        Themed(words, TextBlock.ForegroundProperty, brush);
        return words;
    }

    private static Button IconButton(string code, string name, string tip, Action click, double size = 12)
    {
        var button = new Button { Content = Inherit(Glyph(code, size)), Padding = new Thickness(6, 5, 6, 5), ToolTip = tip };
        Themed(button, StyleProperty, "GhostIconButton");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    // In its button's own color, so it lights up with it.
    private static TextBlock Inherit(TextBlock glyph)
    {
        glyph.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        return glyph;
    }

    // Draws all of it again, where it was scrolled to.
    private void Draw(Goal? focus = null, Goal? focusAddIn = null, int? caret = null)
    {
        if (_drag != null) return;
        var at = _scroll.VerticalOffset;
        var typing = focus == null && focusAddIn == null ? _rows.FirstOrDefault(r => r.Name?.IsKeyboardFocused == true) : null;
        var typedAt = typing?.Name!.CaretIndex ?? 0;
        Build(headingsOnly: false);
        UpdateLayout();
        _scroll.ScrollToVerticalOffset(at);
        Pin();
        if (focus != null && _rows.FirstOrDefault(r => r.Goal == focus)?.Name is { } box) FocusOn(box, caret ?? box.Text.Length);
        else if (focusAddIn != null && _rows.FirstOrDefault(r => r.Kind == Kind.Add && r.Part == focusAddIn)?.Name is { } add) FocusOn(add, add.Text.Length);
        else if (typing != null && _rows.FirstOrDefault(r => r.Kind == typing.Kind && r.Goal == typing.Goal && r.Part == typing.Part)?.Name is { } same)
        {
            same.Focus();
            same.CaretIndex = Math.Min(typedAt, same.Text.Length);
        }
    }

    private void FocusOn(TextBox box, int caret)
    {
        box.Focus();
        box.CaretIndex = Math.Clamp(caret, 0, box.Text.Length);
        InView(box);
    }

    // Scrolls just enough to see it, clear of the pinned heading.
    private void InView(FrameworkElement element)
    {
        UpdateLayout();
        if (!element.IsDescendantOf(_host)) return;
        var top = element.TranslatePoint(new Point(), _host).Y;
        var bottom = top + element.ActualHeight;
        if (top - 52 < _scroll.VerticalOffset) _scroll.ScrollToVerticalOffset(top - 52);
        else if (bottom + 16 > _scroll.VerticalOffset + _scroll.ViewportHeight) _scroll.ScrollToVerticalOffset(bottom + 16 - _scroll.ViewportHeight);
    }

    private void Build(bool headingsOnly)
    {
        _host.Children.Clear();
        _rows.Clear();
        _shares.Clear();
        _counts.Clear();
        foreach (var goal in _steps)
        {
            if (!IsPart(goal))
            {
                if (!Hidden(goal)) Put(StepRow(goal, null));
                continue;
            }
            var folded = headingsOnly || _folded.Contains(goal.Id);
            Put(PartRow(goal, folded));
            if (folded) continue;
            foreach (var step in goal.SubGoals.Where(s => !Hidden(s))) Put(StepRow(step, goal));
            Put(AddRow(goal));
        }
        if (!headingsOnly) Put(EndRow());
    }

    private bool Hidden(Goal step) => _hideDone && step.IsComplete;

    private void Put(Row row)
    {
        row.Face.RenderTransform = row.Shift;
        _rows.Add(row);
        _host.Children.Add(row.Face);
    }

    private static Grid Columns(params double[] widths) // 0 is the one that takes the rest
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        return grid;
    }

    private static void In(Grid grid, int column, UIElement element)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    // The same, centered on the row's first line: the words beside it can take several.
    private static void OnLine(Grid grid, int column, FrameworkElement element)
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        In(grid, column, new Grid { Height = Line, VerticalAlignment = VerticalAlignment.Top, Children = { element } });
    }

    // The tools of a row show when it's pointed at or typed in, and its grip gets clearer.
    private static void Lively(Border face, FrameworkElement grip, string restBrush, params UIElement[] tools)
    {
        void Look()
        {
            var on = face.IsMouseOver || face.IsKeyboardFocusWithin;
            Themed(face, Border.BackgroundProperty, on ? "CardHoverBrush" : restBrush);
            grip.Opacity = face.IsMouseOver ? 1 : 0.45;
            foreach (var tool in tools) tool.Opacity = on ? 1 : 0;
        }
        face.MouseEnter += (_, _) => Look();
        face.MouseLeave += (_, _) => Look();
        face.IsKeyboardFocusWithinChanged += (_, _) => Look();
        Look();
    }

    private Border Grip(string of, Func<Row?> row)
    {
        var dots = new GeometryGroup();
        foreach (var x in new[] { 1.5, 6.5 })
            foreach (var y in new[] { 1.5, 6.5, 11.5 }) dots.Children.Add(new EllipseGeometry(new Point(x, y), 1.4, 1.4));
        dots.Freeze();
        var drawn = new Path { Data = dots, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, (Line - 13) / 2, 0, 0) };
        Themed(drawn, Shape.FillProperty, "MutedTextBrush");
        var grip = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeNS, Child = drawn, ToolTip = "Drag to move (Alt + ↑ ↓)" };
        ToolTipService.SetInitialShowDelay(grip, 900);
        AutomationProperties.SetName(grip, "Move " + of);
        grip.MouseLeftButtonDown += (_, e) =>
        {
            if (row() is { } pressed) Arm(pressed, e.GetPosition(_host).Y);
            e.Handled = true;
        };
        return grip;
    }

    private TextBox NameBox(Goal goal, double size, bool strong, string hint, string name, out Grid face)
    {
        var box = new TextBox { Text = goal.Name, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, MaxLines = 6 };
        Themed(box, StyleProperty, "BareTextBox");
        box.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(box, name);
        var ghost = Words(hint, size, "FaintTextBrush");
        ghost.Margin = new Thickness(7, 0, 0, 0);
        ghost.IsHitTestVisible = false;
        ghost.Visibility = goal.Name.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) =>
        {
            goal.Name = box.Text;
            ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Changed?.Invoke();
        };
        DataObject.AddPastingHandler(box, (_, e) => PasteInto(box, goal, e));
        box.PreviewKeyDown += (_, e) => NameKey(box, goal, e);
        face = new Grid { MinHeight = Line, Children = { box, ghost } };
        return box;
    }

    // How much it counts, out of the ones beside it. Quiet until it's pointed at or edited.
    private TextBox ShareBox(Goal goal, Goal? part)
    {
        var box = new TextBox { Text = Share(goal), FontSize = 12, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 2, 0), ToolTip = part == null ? "How much of the video this is" : "How much of this section it is" };
        Themed(box, StyleProperty, "BareTextBox");
        Themed(box, ForegroundProperty, "MutedTextBrush");
        AutomationProperties.SetName(box, $"Share of {goal.Name}");
        box.GotKeyboardFocus += (_, _) =>
        {
            box.Text = goal.Weight.ToString("0.#");
            Dispatcher.BeginInvoke(box.SelectAll, DispatcherPriority.Input);
        };
        void Take()
        {
            if (double.TryParse(box.Text.Trim().TrimEnd('%'), out var share) && Math.Abs(share - goal.Weight) > 0.05)
            {
                StepEdits.SetShare(ListOf(part), goal, share);
                Changed?.Invoke();
            }
            foreach (var (step, shown) in _shares)
                if (!shown.IsKeyboardFocusWithin || step == goal) shown.Text = Share(step);
        }
        box.LostKeyboardFocus += (_, _) => Take();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) box.Text = Share(goal);
            else if (e.Key != Key.Enter) return;
            _rows.FirstOrDefault(r => r.Goal == goal)?.Name?.Focus();
            e.Handled = true;
        };
        _shares[goal] = box;
        return box;
    }

    private static string Share(Goal goal) => $"{goal.Weight:0.#}%";

    private Row StepRow(Goal step, Goal? part)
    {
        Row? row = null;
        var grid = Columns(24, 26, 0, 52, 28, 28);
        var grip = Grip(step.Name, () => row);
        var done = new CheckBox { IsChecked = step.IsComplete, Margin = new Thickness(2, 0, 0, 0) };
        AutomationProperties.SetName(done, "Done: " + step.Name);
        var name = NameBox(step, 14, false, "What's the step?", "Step", out var words);
        void Ink() => Themed(name, ForegroundProperty, step.IsComplete ? "MutedTextBrush" : "TextBrush");
        Ink();
        done.Click += (_, _) =>
        {
            step.IsComplete = done.IsChecked == true;
            Ink();
            Count();
            Changed?.Invoke();
            if (Hidden(step)) Draw();
        };
        var below = IconButton("\uE710", "Add a step below " + step.Name, "Add a step below (Enter)", () => AddBelow(step));
        var gone = IconButton("\uE711", "Remove " + step.Name, "Remove", () => Remove(step));
        In(grid, 0, grip);
        OnLine(grid, 1, done);
        In(grid, 2, words);
        OnLine(grid, 3, ShareBox(step, part));
        OnLine(grid, 4, below);
        OnLine(grid, 5, gone);
        var face = new Border { Child = grid, CornerRadius = new CornerRadius(7), Margin = new Thickness(part == null ? 0 : Indent, 0, 0, 1), ContextMenu = Menu(name, menu => FillStepMenu(menu, step, part)) };
        Lively(face, grip, "TransparentBrush", below, gone);
        return row = new Row { Kind = part == null ? Kind.Loose : Kind.Step, Goal = step, Part = part, Face = face, Name = name };
    }

    private Row PartRow(Goal part, bool folded)
    {
        Row? row = null;
        var grid = Columns(24, 26, 0, 74, 52, 28, 28);
        var grip = Grip(part.Name, () => row);
        var fold = IconButton(folded ? "\uE76C" : "\uE70D", (folded ? "Open " : "Fold ") + part.Name, folded ? "Show its steps" : "Fold it", () => Fold(part), 11);
        fold.Padding = new Thickness(5);
        var name = NameBox(part, 15, true, "Name this section", "Section", out var words);
        var count = Words("", 12);
        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.Margin = new Thickness(0, 0, 6, 0);
        _counts[part] = count;
        var add = IconButton("\uE710", "Add a step to " + part.Name, "Add a step to this section", () => AddTo(part));
        var gone = IconButton("\uE711", "Remove " + part.Name, "Remove this section and its steps", () => Remove(part));
        In(grid, 0, grip);
        OnLine(grid, 1, fold);
        In(grid, 2, words);
        OnLine(grid, 3, count);
        OnLine(grid, 4, ShareBox(part, null));
        OnLine(grid, 5, add);
        OnLine(grid, 6, gone);
        var face = new Border { Child = grid, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, _rows.Count == 0 ? 0 : 10, 0, 3), ContextMenu = Menu(name, menu => FillPartMenu(menu, part)), Padding = new Thickness(0, 2, 0, 2) };
        Lively(face, grip, "CardBrush", gone);
        ShowCount(part, count);
        return row = new Row { Kind = Kind.Part, Goal = part, Face = face, Name = name };
    }

    // The box at the end of a part. It stays after Enter, for the next one.
    private Row AddRow(Goal part)
    {
        var box = new TextBox { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Text = _drafts.GetValueOrDefault(part, "") };
        Themed(box, StyleProperty, "BareTextBox");
        AutomationProperties.SetName(box, "Add a step to " + part.Name);
        var ghost = Words("Add a step", 14, "FaintTextBrush");
        ghost.Margin = new Thickness(7, 0, 0, 0);
        ghost.IsHitTestVisible = false;
        void Ghost() => ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Ghost();
        box.TextChanged += (_, _) =>
        {
            _drafts[part] = box.Text;
            Ghost();
            Changed?.Invoke();
        };
        void Take(List<string> names)
        {
            if (names.Count == 0) return;
            foreach (var name in names) StepEdits.Add(part.SubGoals, name);
            _drafts.Remove(part);
            Draw(focusAddIn: part);
            Changed?.Invoke();
        }
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || StepEdits.Lines(text) is not { Count: > 1 } lines) return;
            e.CancelCommand();
            Dispatcher.BeginInvoke(() => Take(lines));
        });
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) Take(StepEdits.Lines(box.Text));
            else if (e.Key == Key.Up) Step(box, -1);
            else if (e.Key == Key.Down) Step(box, 1);
            else if (e.Key == Key.Back && box.Text.Length == 0) Step(box, -1);
            else return;
            e.Handled = true;
        };
        var grid = Columns(24, 26, 0);
        var plus = Glyph("\uE710", 11, "FaintTextBrush");
        box.GotKeyboardFocus += (_, _) => Themed(plus, TextBlock.ForegroundProperty, "AccentBrush");
        box.LostKeyboardFocus += (_, _) => Themed(plus, TextBlock.ForegroundProperty, "FaintTextBrush");
        OnLine(grid, 1, plus);
        In(grid, 2, new Grid { MinHeight = Line, Children = { box, ghost } });
        var face = new Border { Child = grid, Background = Brushes.Transparent, CornerRadius = new CornerRadius(7), Margin = new Thickness(Indent, 0, 0, 2), Cursor = Cursors.IBeam };
        face.MouseLeftButtonDown += (_, _) => box.Focus();
        return new Row { Kind = Kind.Add, Part = part, Face = face, Name = box };
    }

    public bool HasDrafts => _drafts.Any(d => _steps.Contains(d.Key) && !string.IsNullOrWhiteSpace(d.Value));

    // For saving: words still in an add box count as added, and a share being typed is taken.
    public void Finish()
    {
        if (_drag is { Settling: false }) EndDrag(keep: false);
        if (_drag is { } landing) LetGo(landing); // a row dropped a moment ago is still sliding into place
        if (_shares.Values.Any(b => b.IsKeyboardFocusWithin)) Keyboard.ClearFocus();
        foreach (var (part, text) in _drafts.Where(d => _steps.Contains(d.Key)))
            foreach (var name in StepEdits.Lines(text)) StepEdits.Add(part.SubGoals, name);
        _drafts.Clear();
        StepEdits.Tidy(_steps);
    }

    private Row EndRow()
    {
        Button Quiet(string text, string name, Action click)
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal, Children = { Inherit(Glyph("\uE710", 10)), Inherit(new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(8, 0, 0, 0) }) } };
            var button = new Button { Content = words, Margin = new Thickness(0, 0, 6, 0) };
            Themed(button, StyleProperty, "QuietButton");
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => click();
            return button;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, _rows.Count == 0 ? 0 : 12, 0, 0) };
        row.Children.Add(Quiet("Add a section", "Add a section", AddPart));
        row.Children.Add(Quiet(HasParts ? "Add a step on its own" : "Add a step", "Add a step on its own", () => AddLoose(_steps.LastOrDefault())));
        var face = new Border();
        if (_steps.Count > 0) face.Child = row;
        else
        {
            var none = Words("Nothing here yet. Start with the first step, or split the video into sections and give each its own steps. A pasted list becomes a step a line.", 13);
            none.TextWrapping = TextWrapping.Wrap;
            none.MaxWidth = 460;
            none.HorizontalAlignment = HorizontalAlignment.Left;
            none.Margin = new Thickness(24, 10, 0, 10);
            face.Child = new StackPanel { Children = { none, row } };
        }
        return new Row { Kind = Kind.End, Face = face };
    }

    private void Count()
    {
        foreach (var (part, shown) in _counts) ShowCount(part, shown);
        Pin();
    }

    private static string CountOf(Goal part) => part.SubGoals.Count == 0 ? "empty" : $"{part.SubGoals.Count(s => s.IsComplete)} of {part.SubGoals.Count}";
    private static void ShowCount(Goal part, TextBlock shown) => shown.Text = CountOf(part);

    // ---------- The part being looked at, pinned to the top ----------

    private void Pin()
    {
        Goal? part = null;
        if (_drag == null && _scroll.VerticalOffset > 0)
        {
            var top = 0.0;
            foreach (var row in _rows)
            {
                if (row.Kind == Kind.Part && top + row.Face.Margin.Top + 4 < _scroll.VerticalOffset && !_folded.Contains(row.Goal!.Id)) part = row.Goal;
                else if (row.Kind is Kind.Part or Kind.Loose or Kind.End && top < _scroll.VerticalOffset + 40) part = null;
                top += row.Face.ActualHeight + row.Face.Margin.Top + row.Face.Margin.Bottom;
                if (top > _scroll.VerticalOffset + 40 && row.Kind != Kind.Part) break;
            }
        }
        _pinned.Visibility = part == null ? Visibility.Collapsed : Visibility.Visible;
        if (part == null)
        {
            _pinnedPart = null;
            return;
        }
        if (part == _pinnedPart && _pinned.Tag as string == part.Name + CountOf(part)) return;
        _pinnedPart = part;
        _pinned.Tag = part.Name + CountOf(part);

        var name = Words(Blank(part) ? "This section" : part.Name, 14, "TextBrush");
        name.FontWeight = FontWeights.SemiBold;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var up = new Button { Content = name, HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "Back to the top of this section", Padding = new Thickness(6, 4, 6, 4) };
        Themed(up, StyleProperty, "RowButton");
        AutomationProperties.SetName(up, "Back to the top of " + part.Name);
        up.Click += (_, _) => { if (_rows.FirstOrDefault(r => r.Goal == part) is { } row) _scroll.ScrollToVerticalOffset(row.Face.TranslatePoint(new Point(), _host).Y); };
        var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Inherit(Glyph("\uE710", 10)), Inherit(new TextBlock { Text = "Add a step", FontSize = 12.5, Margin = new Thickness(7, 0, 0, 0) }) } } };
        Themed(add, StyleProperty, "QuietButton");
        Themed(add, ForegroundProperty, "AccentBrush");
        AutomationProperties.SetName(add, "Add a step to this section");
        add.Click += (_, _) => AddTo(part);
        var count = Words(CountOf(part), 12);
        count.Margin = new Thickness(10, 0, 12, 0);
        DockPanel.SetDock(add, Dock.Right);
        DockPanel.SetDock(count, Dock.Right);
        var line = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 4, 6, 4), Child = new DockPanel { Children = { add, count, up } } };
        Themed(line, Border.BackgroundProperty, "CardBrush");
        Themed(line, Border.BorderBrushProperty, "BorderBrush");
        _pinned.Padding = new Thickness(0, 0, 0, 6);
        _pinned.Child = line;
    }

    // ---------- Adding, removing, folding ----------

    private void Fold(Goal part)
    {
        if (!_folded.Remove(part.Id)) _folded.Add(part.Id);
        Draw();
        Changed?.Invoke();
    }

    private void AddPart()
    {
        var part = StepEdits.Add(_steps, "");
        _empty.Add(part.Id);
        Draw(focus: part);
        Changed?.Invoke();
    }

    private void AddTo(Goal part)
    {
        _folded.Remove(part.Id);
        Draw(focusAddIn: part);
    }

    private void AddLoose(Goal? after) => Added(StepEdits.Add(_steps, "", after == null ? null : _steps.IndexOf(after) + 1));

    private void AddBelow(Goal step)
    {
        var list = ListOf(PartOf(step));
        Added(StepEdits.Add(list, "", list.IndexOf(step) + 1));
    }

    private void Added(Goal step)
    {
        Draw(focus: step);
        Changed?.Invoke();
    }

    private Action? _undo;

    private void Remove(Goal goal)
    {
        var part = PartOf(goal);
        var list = ListOf(part);
        var at = list.IndexOf(goal);
        if (at < 0) return;
        var shares = list.ToDictionary(g => g, g => g.Weight);
        var wasEmptyPart = _empty.Contains(goal.Id);
        if (part != null && list.Count == 1) _empty.Add(part.Id); // it's still a part, with nothing in it
        StepEdits.Remove(list, goal);
        Draw();
        Changed?.Invoke();
        if (Blank(goal) && goal.SubGoals.Count == 0) return; // nothing lost
        _undo = () =>
        {
            if (part != null && !_steps.Contains(part)) return;
            StepEdits.Insert(list, goal, at);
            if (wasEmptyPart) _empty.Add(goal.Id);
            if (list.Count == shares.Count && list.All(shares.ContainsKey)) foreach (var g in list) g.Weight = shares[g]; // as it was
            if (part != null) _folded.Remove(part.Id);
            Draw(focus: goal);
            Changed?.Invoke();
        };
        Removed?.Invoke(goal.SubGoals.Count > 0 ? $"“{(Blank(goal) ? "A section" : goal.Name)}” and its {goal.SubGoals.Count} step{(goal.SubGoals.Count == 1 ? "" : "s")}" : $"“{goal.Name}”");
    }

    public void Undo()
    {
        var undo = _undo;
        _undo = null;
        undo?.Invoke();
    }

    // ---------- Keys ----------

    private void NameKey(TextBox box, Goal goal, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
        {
            Nudge(goal, key == Key.Up ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (key)
        {
            case Key.Enter when IsPart(goal):
                _folded.Remove(goal.Id);
                if (goal.SubGoals.Count == 0) Draw(focusAddIn: goal);
                else Added(StepEdits.Add(goal.SubGoals, "", 0));
                break;
            case Key.Enter: AddBelow(goal); break;
            case Key.Back when box.Text.Length == 0 && goal.SubGoals.Count == 0:
                if (!Step(box, -1)) Step(box, 1);
                Remove(goal); // and the caret stays where it went
                break;
            case Key.Up when box.GetLineIndexFromCharacterIndex(box.CaretIndex) <= 0: Step(box, -1); break;
            case Key.Down when box.GetLineIndexFromCharacterIndex(box.CaretIndex) >= box.LineCount - 1: Step(box, 1); break;
            default: return;
        }
        e.Handled = true;
    }

    // To the name above or below, if there is one.
    private bool Step(TextBox from, int way)
    {
        var named = _rows.Where(r => r.Name != null).ToList();
        var at = named.FindIndex(r => r.Name == from) + way;
        if (at < 0 || at >= named.Count) return false;
        FocusOn(named[at].Name!, named[at].Name!.Text.Length);
        return true;
    }

    private void PasteInto(TextBox box, Goal goal, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || StepEdits.Lines(text) is not { Count: > 1 } lines) return;
        // A list: the first line goes here, the rest become steps after it.
        e.CancelCommand();
        Dispatcher.BeginInvoke(() =>
        {
            box.SelectedText = lines[0];
            var part = IsPart(goal);
            var list = part ? goal.SubGoals : ListOf(PartOf(goal));
            var at = part ? 0 : list.IndexOf(goal) + 1;
            Goal? last = null;
            foreach (var line in lines.Skip(1)) last = StepEdits.Add(list, line, at++);
            Draw(focus: last);
            Changed?.Invoke();
        });
    }

    // One place up or down; past the end of a part, into the next.
    private void Nudge(Goal goal, int way)
    {
        var part = PartOf(goal);
        var list = ListOf(part);
        var to = list.IndexOf(goal) + way;
        if (to >= 0 && to < list.Count)
        {
            if (way < 0) StepEdits.Move(list, list, goal, before: list[to]);
            else StepEdits.Move(list, list, goal, after: list[to]);
        }
        else
        {
            if (part == null) return;
            var next = _steps.IndexOf(part) + way;
            while (next >= 0 && next < _steps.Count && !IsPart(_steps[next])) next += way;
            if (next < 0 || next >= _steps.Count) return;
            MoveTo(goal, _steps[next], before: way > 0 ? _steps[next].SubGoals.FirstOrDefault() : null);
            return;
        }
        Draw(focus: goal);
        Changed?.Invoke();
    }

    private void MoveTo(Goal goal, Goal? part, Goal? before = null, Goal? after = null)
    {
        var from = PartOf(goal);
        if (from != null && from != part && from.SubGoals.Count == 1) _empty.Add(from.Id);
        if (part != null) _folded.Remove(part.Id);
        StepEdits.Move(ListOf(from), ListOf(part), goal, before, after);
        Draw(focus: goal);
        Changed?.Invoke();
    }

    // ---------- Right click ----------

    private static MenuItem Item(string text, Action click, bool on = true)
    {
        var item = new MenuItem { Header = text, IsEnabled = on };
        item.Click += (_, _) => click();
        return item;
    }

    // Opened on the name or anywhere else on the row, with what a text box offers at the end.
    private static ContextMenu Menu(TextBox name, Action<ContextMenu> fill)
    {
        var menu = new ContextMenu();
        name.ContextMenu = menu;
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            fill(menu);
            menu.Items.Add(new Separator());
            foreach (var command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste }) menu.Items.Add(new MenuItem { Command = command, CommandTarget = name });
        };
        return menu;
    }

    private void FillStepMenu(ContextMenu menu, Goal step, Goal? part)
    {
        menu.Items.Add(Item("Add a step below", () => AddBelow(step)));
        var parts = _steps.Where(p => IsPart(p) && p != part && p != step).ToList();
        if (parts.Count > 0 || part != null)
        {
            var move = new MenuItem { Header = "Move to" };
            foreach (var to in parts) move.Items.Add(Item(Blank(to) ? "Section without a name" : to.Name.Replace("_", "__"), () => MoveTo(step, to)));
            if (part != null) move.Items.Add(Item("On its own, outside the section", () => MoveTo(step, null, after: part)));
            menu.Items.Add(move);
        }
        if (part == null) menu.Items.Add(Item("Make it a section", () => { _empty.Add(step.Id); Draw(focusAddIn: step); Changed?.Invoke(); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remove", () => Remove(step)));
    }

    private void FillPartMenu(ContextMenu menu, Goal part)
    {
        menu.Items.Add(Item("Add a step", () => AddTo(part)));
        menu.Items.Add(Item(_folded.Contains(part.Id) ? "Show its steps" : "Fold it", () => Fold(part)));
        var all = part.SubGoals.All(s => s.IsComplete);
        menu.Items.Add(Item(all ? "Untick all its steps" : "Tick all its steps", () =>
        {
            foreach (var step in part.SubGoals) step.IsComplete = !all;
            Draw();
            Changed?.Invoke();
        }, part.SubGoals.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Remove this section and its steps", () => Remove(part)));
    }

    // ---------- Dragging ----------

    private sealed class Drag
    {
        public required Goal Goal { get; init; }
        public required double PressedAt { get; init; }
        public Row Row = null!;
        public double Grab;                     // from the row's top to the pointer
        public bool Live, Settling, Keep;
        public List<Row> Others = new();
        public double[] Tops = Array.Empty<double>(); // of the others, where they are without a shift
        public double Top, Height;              // the dragged row's, margins included
        public int Slot;
        public Row? Lit;                        // the heading of the part it would go to
    }

    private Drag? _drag;
    private Func<IInputElement, double> _pointer = over => Mouse.GetPosition(over).Y; // these two are the mouse, for tests to stand in for
    private Func<bool> _hold;
    private readonly DispatcherTimer _edge = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };

    private void Arm(Row row, double y)
    {
        if (_drag != null || row.Goal == null) return;
        _drag = new Drag { Goal = row.Goal, PressedAt = y, Row = row, Grab = y - TopOf(row) };
        if (!_hold()) _drag = null;
    }

    private double TopOf(Row row) => row.Face.TranslatePoint(new Point(), _host).Y - row.Face.Margin.Top - row.Shift.Y;
    private static double HeightOf(Row row) => row.Face.ActualHeight + row.Face.Margin.Top + row.Face.Margin.Bottom;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is not { Settling: false } drag) return;
        var y = e.GetPosition(_host).Y;
        if (!drag.Live)
        {
            if (Math.Abs(y - drag.PressedAt) < 4) return;
            Lift(drag, y);
        }
        Follow(y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag is { Settling: false }) EndDrag(keep: _drag.Live);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag is { Settling: false }) EndDrag(keep: false);
    }

    // The row comes loose. A part takes its steps along, so then only the headings are left on screen.
    private void Lift(Drag drag, double pointer)
    {
        Focusable = true;
        Focus();
        if (drag.Row.Kind == Kind.Part)
        {
            var onScreen = pointer - _scroll.VerticalOffset;
            Build(headingsOnly: true);
            _host.MinHeight = _scroll.ViewportHeight; // it doesn't jump around when it gets short
            UpdateLayout();
            drag.Row = _rows.First(r => r.Goal == drag.Goal);
            _scroll.ScrollToVerticalOffset(TopOf(drag.Row) + drag.Grab - onScreen);
            UpdateLayout();
        }
        drag.Live = true;
        drag.Others = _rows.Where(r => r != drag.Row && r.Kind != Kind.End).ToList();
        drag.Tops = drag.Others.Select(TopOf).ToArray();
        drag.Top = TopOf(drag.Row);
        drag.Height = HeightOf(drag.Row);
        drag.Slot = drag.Tops.Count(t => t < drag.Top);
        var face = drag.Row.Face;
        Panel.SetZIndex(face, 10);
        Themed(face, Border.BackgroundProperty, "BgBrush"); // solid in every theme
        face.BorderThickness = new Thickness(1);
        face.Padding = new Thickness(0);
        Themed(face, Border.BorderBrushProperty, "AccentBrush");
        face.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Direction = 270, Opacity = 0.35 };
        Cursor = Cursors.SizeNS;
        _pinned.Visibility = Visibility.Collapsed;
        _edge.Start();
    }

    // The row under the pointer, the others around the place it would go.
    private void Follow(double pointer)
    {
        if (_drag is not { Live: true, Settling: false } drag) return;
        var end = drag.Others.Count == 0 ? drag.Top + drag.Height : Math.Max(drag.Top + drag.Height, drag.Tops[^1] + HeightOf(drag.Others[^1]));
        var top = Math.Clamp(pointer - drag.Grab, -8, Math.Max(0, end - drag.Height + 8));
        drag.Row.Shift.BeginAnimation(TranslateTransform.YProperty, null);
        drag.Row.Shift.Y = top - drag.Top;

        // The nearest place it may go.
        var best = drag.Slot;
        var nearest = double.MaxValue;
        var place = 0.0;
        for (var slot = 0; slot <= drag.Others.Count; slot++)
        {
            if (Allowed(drag, slot) && Math.Abs(place - top) < nearest) (best, nearest) = (slot, Math.Abs(place - top));
            if (slot < drag.Others.Count) place += HeightOf(drag.Others[slot]);
        }
        drag.Slot = best;
        MakeRoom(drag);

        var into = Place(drag, best).Part;
        var lit = into == null ? null : _rows.FirstOrDefault(r => r.Goal == into);
        if (drag.Row.Kind == Kind.Loose) drag.Row.Shift.X = into == null ? 0 : Indent;
        if (lit == drag.Lit) return;
        if (drag.Lit != null) drag.Lit.Face.BorderThickness = new Thickness(0);
        if (lit != null && lit != drag.Row)
        {
            Themed(lit.Face, Border.BorderBrushProperty, "AccentBrush");
            lit.Face.BorderThickness = new Thickness(1);
        }
        drag.Lit = lit;
    }

    private void MakeRoom(Drag drag)
    {
        var place = 0.0;
        for (var i = 0; i < drag.Others.Count; i++)
        {
            var row = drag.Others[i];
            var shift = place + (i >= drag.Slot ? drag.Height : 0) - drag.Tops[i];
            place += HeightOf(row);
            if (Math.Abs(shift - row.ShiftTo) < 0.5) continue;
            row.ShiftTo = shift;
            SlideTo(row.Shift, shift);
        }
    }

    private static void SlideTo(TranslateTransform shift, double to, Action? then = null)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            shift.Y = to;
            then?.Invoke();
            return;
        }
        var slide = new DoubleAnimation(to, Slide) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        if (then != null) slide.Completed += (_, _) => then();
        shift.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    // A step out of a part stays in one: between two parts it goes to the nearest end of either.
    private static bool Allowed(Drag drag, int slot)
    {
        if (drag.Row.Kind == Kind.Part) return true;
        var above = slot > 0 ? drag.Others[slot - 1] : null;
        return drag.Row.Kind == Kind.Loose || above?.Kind is Kind.Part or Kind.Step;
    }

    // Where a slot is among the steps: in which part, and next to what.
    private (Goal? Part, Goal? Before, Goal? After) Place(Drag drag, int slot)
    {
        var above = slot > 0 ? drag.Others[slot - 1] : null;
        var below = slot < drag.Others.Count ? drag.Others[slot] : null;
        if (drag.Row.Kind == Kind.Part) return (null, below?.Goal, above?.Goal);
        switch (above?.Kind)
        {
            case Kind.Part when _folded.Contains(above.Goal!.Id):
                return drag.Row.Kind == Kind.Loose ? (null, null, above.Goal) : (above.Goal, null, above.Goal!.SubGoals.LastOrDefault());
            case Kind.Part:
                return (above.Goal, below?.Kind == Kind.Step ? below.Goal : null, null);
            case Kind.Step:
                return (above.Part, below?.Kind == Kind.Step && below.Part == above.Part ? below.Goal : null, above.Goal);
            case Kind.Add: return (null, null, above.Part);
            case Kind.Loose: return (null, null, above.Goal);
            default: return (null, _steps.FirstOrDefault(s => s != drag.Goal), null);
        }
    }

    private void ScrollAtEdge()
    {
        if (_drag is not { Live: true, Settling: false }) return;
        var at = _pointer(_scroll);
        var speed = at < EdgeZone ? -(EdgeZone - at) / EdgeZone : at > _scroll.ViewportHeight - EdgeZone ? (at - _scroll.ViewportHeight + EdgeZone) / EdgeZone : 0;
        if (speed == 0) return;
        _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + Math.Clamp(speed, -1.6, 1.6) * 13);
        _scroll.UpdateLayout();
        Follow(_pointer(_host));
    }

    private void EndDrag(bool keep)
    {
        if (_drag is not { } drag) return;
        _edge.Stop();
        (drag.Settling, drag.Keep) = (true, keep);
        ReleaseMouseCapture();
        ClearValue(CursorProperty);
        if (IsKeyboardFocused) Keyboard.ClearFocus();
        Focusable = false;
        if (!drag.Live)
        {
            _drag = null;
            return;
        }
        if (!keep) drag.Slot = drag.Tops.Count(t => t < drag.Top);
        MakeRoom(drag);
        var place = drag.Others.Take(drag.Slot).Sum(HeightOf);
        SlideTo(drag.Row.Shift, place - drag.Top, () => LetGo(drag));
    }

    private void LetGo(Drag drag)
    {
        if (_drag != drag) return;
        _drag = null;
        var keep = drag.Keep;
        var (part, before, after) = Place(drag, drag.Slot);
        var from = PartOf(drag.Goal);
        var onScreen = drag.Others.Take(drag.Slot).Sum(HeightOf) - _scroll.VerticalOffset;
        _host.MinHeight = 0;
        var order = string.Join("|", ListOf(part).Select(g => g.Id));
        if (keep)
        {
            if (from != null && from != part && from.SubGoals.Count == 1) _empty.Add(from.Id);
            StepEdits.Move(ListOf(from), ListOf(part), drag.Goal, before, after);
        }
        Draw();
        if (drag.Row.Kind == Kind.Part && _rows.FirstOrDefault(r => r.Goal == drag.Goal) is { } row) _scroll.ScrollToVerticalOffset(TopOf(row) - onScreen); // where it was let go
        if (keep && (from != part || order != string.Join("|", ListOf(part).Select(g => g.Id)))) Changed?.Invoke();
    }
}
