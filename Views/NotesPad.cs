using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BijouHub.Services;

namespace BijouHub.Views;

// Notes with a row of tabs over them: All, General, a topic, a project. The same on Home and in the notes widget (see
// Services.NotesBook, which has the text). Built in code so it takes the app's theme wherever it is.
public sealed class NotesPad : Grid
{
    private const double ColumnLeast = 230;   // All, side by side: how narrow a note may get
    private const int LongNote = 12;          // All: a note of more lines than this is cut, until it's clicked or opened

    private readonly NotesBook _book;
    private readonly bool _home;
    private readonly FrameworkElement? _today; // Home's own box for today's notes, with the earlier days under it
    private readonly TabStrip _strip = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly Grid _middle = new();
    private readonly Border _paper = new() { BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
    private readonly List<(string Key, TextBox Box, TextBlock Hint)> _boxes = new();
    private readonly Dictionary<string, (int Caret, double Scrolled)> _left = new(); // where each note was left
    private readonly HashSet<string> _opened = new(); // long ones shown whole in All
    private readonly DispatcherTimer _barGoes = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly double _textSize;
    private double _size = 1;
    private string _on;
    private string? _beforeSession, _renaming;
    private DateTime _typedAt;
    private bool _showing;
    private Border? _bar;
    private Popup? _picker;
    private (Button? Under, DateTime At) _put; // the list was just put away by a press on the button that opens it
    private bool _barSays; // it's telling what was done, not offering to move the selection
    private Action? _spread;
    private readonly Steady? _steady;

    public NotesPad(NotesBook book, bool home, string? start = null, FrameworkElement? today = null)
    {
        (_book, _home, _today, _textSize) = (book, home, today, home ? 14.5 : 14);
        _on = start != null && _book.Tabs(home).Any(t => t.Key == start) ? start : Usual;

        Themed(_paper, Border.BackgroundProperty, "CardBrush");
        Themed(_paper, Border.BorderBrushProperty, "BorderBrush");
        Themed(_paper, Border.CornerRadiusProperty, "CornerRadiusBase");
        _paper.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _paper) FocusText(); };
        _middle.Children.Add(_paper);
        FrameworkElement middle = home ? _steady = new Steady(today) { Child = _middle } : _middle;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        SetRow(middle, 1);
        Children.Add(_strip);
        Children.Add(middle);

        _strip.More.Click += (_, _) => Pick(_strip.More, null, _strip.Unseen.ToList(), key => Go(key));
        _strip.Add.Click += (_, _) => Pick(_strip.Add, "Name a topic, or find a project", null, Added);
        _strip.Sorted += shown => _book.Sort(shown);
        _barGoes.Tick += (_, _) => HideBar();
        _book.Changed += ShowText;
        _book.TabsChanged += TabsChanged;
        _book.Renamed += NameChanged;
        _book.InSession += SessionChanged;
        PreviewKeyDown += Keys;
        _paper.SizeChanged += (_, e) => { if (e.WidthChanged) _spread?.Invoke(); };
        Draw();
    }

    public event Action? SelectedChanged;
    public event Action<string>? ProjectWanted; // "Open the project"

    public string Selected => _on;

    // On Home: how tall the notes are at least. They take more when the page has it.
    public double Tall
    {
        set { if (_steady is { } steady && steady.Tall != value) { steady.Tall = value; steady.InvalidateMeasure(); } }
    }

    // Someone's writing today's notes in here (Home's own box for them isn't the one with the cursor).
    public bool TypingToday => _boxes.Any(b => b.Key == NotesBook.Today && b.Box.IsKeyboardFocusWithin);

    private string Usual => _home ? NotesBook.Today : NotesBook.General;
    private bool TypingNow => IsKeyboardFocusWithin && DateTime.Now - _typedAt < TimeSpan.FromSeconds(10);

    // The window it's in is gone; the book goes on.
    public void Detach()
    {
        _barGoes.Stop();
        ClosePicker();
        _book.Changed -= ShowText;
        _book.TabsChanged -= TabsChanged;
        _book.Renamed -= NameChanged;
        _book.InSession -= SessionChanged;
    }

    public void SetTextSize(double size)
    {
        _size = size;
        foreach (var (_, box, hint) in _boxes) box.FontSize = hint.FontSize = _textSize * size;
        DrawTabs();
        if (_on == NotesBook.All) DrawPaper();
    }

    // ---------- Going to a tab ----------

    public void Go(string key, bool focus = true)
    {
        ClosePicker();
        if (key != _on)
        {
            KeepPlace();
            _on = key;
            Draw();
            Motion.Fade(_paper);
            SelectedChanged?.Invoke();
        }
        if (focus) FocusText();
    }

    // Ctrl+Tab: the next one, round and round.
    public void GoNext(int by)
    {
        var tabs = _book.Tabs(_home);
        var at = tabs.FindIndex(t => t.Key == _on);
        Go(tabs[((at + by) % tabs.Count + tabs.Count) % tabs.Count].Key);
    }

    // Ctrl+Shift+PageUp and PageDown: the open tab, one place along.
    private void Shift(int by)
    {
        var row = _book.Tabs(_home).Select(t => t.Key).Where(NotesBook.CanSort).ToList();
        var at = row.IndexOf(_on);
        if (at < 0 || at + by < 0 || at + by >= row.Count) return;
        (row[at], row[at + by]) = (row[at + by], row[at]);
        _book.Sort(row);
    }

    private void Added(string key)
    {
        _book.Open(key);
        Go(key);
    }

    private void Close(string key)
    {
        if (key == _on)
        {
            // To the one beside it.
            var tabs = _book.Tabs(_home);
            var at = tabs.FindIndex(t => t.Key == key);
            Go(tabs[at + 1 < tabs.Count ? at + 1 : at - 1].Key, focus: false);
        }
        _book.Close(key);
    }

    private void TabsChanged()
    {
        if (_book.Tabs(_home).All(t => t.Key != _on))
        {
            // Its tab is gone: the session on it is over, or it was deleted on another computer. Not under someone typing.
            if (TypingNow && _book.Describe(_on) != null) _book.Open(_on);
            else
            {
                _on = _beforeSession != null && _book.Tabs(_home).Any(t => t.Key == _beforeSession) ? _beforeSession : Usual;
                Draw();
                SelectedChanged?.Invoke();
                return;
            }
        }
        DrawTabs();
        if (_on == NotesBook.All && !_paper.IsKeyboardFocusWithin) DrawPaper();
    }

    private void NameChanged(string before, string now)
    {
        if (_left.Remove(before, out var place)) _left[now] = place;
        if (_opened.Remove(before)) _opened.Add(now);
        if (_beforeSession == before) _beforeSession = now;
        if (_on != before) return;
        KeepPlace();
        if (_left.Remove(before, out place)) _left[now] = place;
        _on = now;
        DrawPaper();
        SelectedChanged?.Invoke();
    }

    // The project being worked on comes up by itself in the widget, unless something's being written.
    private void SessionChanged(string? before, string? now)
    {
        if (_home) return;
        if (now == null) _beforeSession = null;
        if (now == null || TypingNow) return;
        if (_on != before && _on != now) _beforeSession = _on;
        Go(now, focus: false);
    }

    private void KeepPlace()
    {
        if (_boxes is [var only]) _left[only.Key] = (only.Box.CaretIndex, only.Box.VerticalOffset);
    }

    private void FocusText() => Dispatcher.BeginInvoke(() =>
    {
        if (_on == NotesBook.Today && _today != null) { Within<TextBox>(_today).FirstOrDefault()?.Focus(); return; }
        if (_boxes is [var only]) only.Box.Focus();
    }, DispatcherPriority.Input);

    private void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_picker != null || _bar != null))
        {
            var picking = _picker != null;
            ClosePicker();
            HideBar();
            if (picking) FocusText();
            e.Handled = true;
        }
        else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Pick(_strip.Add, "Name a topic, or find a project", null, Added);
            e.Handled = true;
        }
        else if (e.Key is Key.PageUp or Key.PageDown && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            Shift(e.Key == Key.PageUp ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            GoNext(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }

    // ---------- The row of tabs ----------

    private void Draw()
    {
        DrawTabs();
        DrawPaper();
    }

    private void DrawTabs()
    {
        var tabs = _book.Tabs(_home);
        _strip.Show(tabs.Select(t => (t.Key, TabOf(t))).ToList(), _on);
    }

    private double TabText => 13.5 * Math.Clamp(_size, 0.9, 1.4);

    private FrameworkElement TabOf(NoteTab tab)
    {
        var on = tab.Key == _on;
        if (tab.Key == _renaming) return RenameBox(tab);

        var name = new TextBlock { Text = tab.Name, FontSize = TabText, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal };
        Themed(name, TextBlock.ForegroundProperty, on ? "TextBrush" : "MutedTextBrush");
        var inside = new DockPanel();
        if (Mark(tab) is { } mark) inside.Children.Add(mark);
        inside.Children.Add(name);

        var topic = NotesBook.IsTopic(tab.Key);
        var go = Quiet(inside, tab.Name + " tab", new Thickness(10, 5, on && tab.CanClose ? 5 : 10, 5));
        go.ToolTip = tab.InSession ? tab.Name + ", in a session" : topic ? tab.Name + ". Double-click to rename" : tab.Name;
        AutomationProperties.SetItemStatus(go, on ? "current" : "");
        go.Click += (_, _) => Go(tab.Key);
        if (topic) go.MouseDoubleClick += (_, e) => { Rename(tab.Key); e.Handled = true; };

        var row = new DockPanel();
        if (on && tab.CanClose)
        {
            var shut = Quiet(Icon("\uE711", 9), $"Close {tab.Name}, its notes stay", new Thickness(5, 5, 6, 5));
            shut.ToolTip = "Close the tab. The notes stay";
            shut.VerticalAlignment = VerticalAlignment.Center;
            shut.Click += (_, _) => Close(tab.Key);
            DockPanel.SetDock(shut, Dock.Right);
            row.Children.Add(shut);
        }
        row.Children.Add(go);

        var around = new Border { Child = row, CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center };
        if (on) Themed(around, Border.BackgroundProperty, "PickedBrush");
        if (tab.CanClose) around.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) Close(tab.Key); };
        if (topic || NotesBook.IsProject(tab.Key)) around.ContextMenu = MenuFor(tab);
        return around;
    }

    // In front of a project's name: its channel's color, or a play sign while there's a session on it.
    private static FrameworkElement? Mark(NoteTab tab)
    {
        FrameworkElement? mark = null;
        if (tab.InSession)
        {
            mark = Icon("\uE768", 11);
            Themed(mark, TextBlock.ForegroundProperty, "AccentBrush");
        }
        else if (NotesBook.IsProject(tab.Key))
        {
            var dot = new Ellipse { Width = 8, Height = 8 };
            if (tab.Color is { } color) dot.Fill = (Brush)new BrushConverter().ConvertFromString(color)!;
            else Themed(dot, Shape.FillProperty, "MutedTextBrush");
            mark = dot;
        }
        if (mark == null) return null;
        mark.Margin = new Thickness(0, 1, 7, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(mark, Dock.Left);
        return mark;
    }

    private ContextMenu MenuFor(NoteTab tab)
    {
        var menu = new ContextMenu();
        void Add(string what, Action does)
        {
            var item = new MenuItem { Header = what };
            item.Click += (_, _) => does();
            menu.Items.Add(item);
        }
        if (NotesBook.IsTopic(tab.Key)) Add("Rename", () => Rename(tab.Key));
        else Add("Open the project", () => ProjectWanted?.Invoke(tab.Key));
        if (tab.CanClose) Add("Close tab", () => Close(tab.Key));
        else Add("Keep this tab after the session", () => _book.Open(tab.Key));
        if (NotesBook.IsTopic(tab.Key))
        {
            menu.Items.Add(new Separator());
            Add("Delete note", () => Delete(tab));
        }
        return menu;
    }

    private void Delete(NoteTab tab)
    {
        if (tab.Key == _on) Go(Usual, focus: false);
        if (_book.DeleteTopic(tab.Key) is { } back) Tell($"Deleted {tab.Name}", back);
    }

    private void Rename(string key)
    {
        _renaming = key;
        DrawTabs();
    }

    private FrameworkElement RenameBox(NoteTab tab)
    {
        var box = new TextBox { Text = tab.Name, FontSize = TabText, MinWidth = 110, MaxWidth = 200, MaxLength = TopicNotes.LongestName, Padding = new Thickness(7, 3, 7, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, "Name of the note");
        var done = false;
        void Done(bool keep)
        {
            if (done) return; // Enter or Esc has settled it; losing the cursor then isn't another answer
            done = true;
            _renaming = null;
            if (keep) _book.RenameTopic(tab.Key, box.Text);
            DrawTabs();
        }
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            Done(e.Key == Key.Enter);
            FocusText();
            e.Handled = true;
        };
        box.LostKeyboardFocus += (_, _) => Done(true);
        box.Loaded += (_, _) => Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
        return box;
    }

    // ---------- The paper ----------

    private void DrawPaper()
    {
        HideBar();
        _boxes.Clear();
        _spread = null;
        _paper.Child = null;
        _paper.Child = _on == NotesBook.Today && _today != null ? _today : _on == NotesBook.All ? AllNotes() : OneNote();
    }

    private UIElement OneNote()
    {
        var tab = _book.Describe(_on)!;
        var inside = NoteBox(tab, alone: true);
        inside.Margin = new Thickness(13, 10, 4, 6);
        var box = _boxes[0].Box;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        SpellCheck.SetIsEnabled(box, true);
        // The first time, on from what's there; after that, where it was left.
        var place = _left.TryGetValue(_on, out var left) ? left : (Caret: box.Text.Length, Scrolled: double.NaN);
        box.CaretIndex = Math.Min(place.Caret, box.Text.Length);
        box.Loaded += (_, _) => { if (double.IsNaN(place.Scrolled)) box.ScrollToEnd(); else box.ScrollToVerticalOffset(place.Scrolled); };
        return inside;
    }

    // Everything at once, each under its name, side by side where there's the width for it. Written in like any other.
    private UIElement AllNotes()
    {
        var columns = new Grid { Margin = new Thickness(15, 6, 11, 8) };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = columns };
        var parts = new List<(FrameworkElement Part, double Tall)>();
        foreach (var tab in _book.Everything(_home))
        {
            var title = new TextBlock { Text = tab.Name, FontSize = TabText, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Themed(title, TextBlock.ForegroundProperty, "MutedTextBrush");
            var name = new DockPanel();
            if (Mark(tab) is { } mark) name.Children.Add(mark);
            name.Children.Add(title);
            var open = Quiet(name, "Only " + tab.Name, new Thickness(6, 3, 6, 3));
            open.ToolTip = "Open just this one";
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(-7, 0, 0, 2);
            open.Click += (_, _) => { if (tab.CanClose) _book.Open(tab.Key); Go(tab.Key); };

            var note = NoteBox(tab, alone: false);
            var box = _boxes[^1].Box;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            var rest = new TextBlock { Text = "Show all of it", FontSize = 13 };
            Themed(rest, TextBlock.ForegroundProperty, "AccentBrush");
            var whole = Quiet(rest, "Show all of " + tab.Name, new Thickness(6, 2, 6, 2));
            whole.HorizontalAlignment = HorizontalAlignment.Left;
            whole.Margin = new Thickness(-7, 2, 0, 0);
            whole.Visibility = Visibility.Collapsed;
            void Whole()
            {
                _opened.Add(tab.Key);
                box.MaxHeight = double.PositiveInfinity;
                whole.Visibility = Visibility.Collapsed;
            }
            whole.Click += (_, _) => Whole();
            box.GotKeyboardFocus += (_, _) => Whole();
            if (!_opened.Contains(tab.Key))
            {
                box.MaxHeight = LongNote * box.FontSize * 1.4;
                box.SizeChanged += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (double.IsInfinity(box.MaxHeight)) return;
                    if (box.GetRectFromCharacterIndex(0) is { IsEmpty: false, Height: > 0 } line) box.MaxHeight = LongNote * line.Height + 0.5; // whole lines
                    whole.Visibility = box.ExtentHeight > box.MaxHeight + 2 ? Visibility.Visible : Visibility.Collapsed;
                }, DispatcherPriority.Loaded);
            }

            var lines = NoteText.Lines(box.Text).Sum(l => 1 + l.Length / 32);
            parts.Add((new StackPanel { Margin = new Thickness(0, 7, 0, 13), Children = { open, note, whole } }, Math.Min(lines, 13) + 3));
        }

        var across = 0;
        _spread = () =>
        {
            var room = _paper.ActualWidth - 30;
            var fit = room <= 0 ? 1 : Math.Clamp((int)((room + 28) / (ColumnLeast * _size + 28)), 1, parts.Count);
            if (fit == across) return;
            across = fit;
            foreach (var old in columns.Children.OfType<Panel>()) old.Children.Clear();
            columns.Children.Clear();
            columns.ColumnDefinitions.Clear();
            var stacks = Enumerable.Range(0, fit).Select(_ => (Stack: new StackPanel(), Tall: 0.0)).ToArray();
            foreach (var (part, tall) in parts)
            {
                var at = Array.FindIndex(stacks, s => s.Tall == stacks.Min(x => x.Tall)); // the shortest so far
                stacks[at].Stack.Children.Add(part);
                stacks[at].Tall += tall;
            }
            for (var i = 0; i < fit; i++)
            {
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                stacks[i].Stack.Margin = new Thickness(i == 0 ? 0 : 14, 0, i == fit - 1 ? 0 : 14, 0);
                SetColumn(stacks[i].Stack, i);
                columns.Children.Add(stacks[i].Stack);
            }
        };
        _spread();

        // The wheel scrolls all of it, whatever it's over, and then the page it's on.
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            e.Handled = true;
            if (e.Delta > 0 ? scroll.VerticalOffset > 0 : scroll.VerticalOffset < scroll.ScrollableHeight) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta * 0.5);
            else (Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
        };
        return scroll;
    }

    private Grid NoteBox(NoteTab tab, bool alone)
    {
        var box = new TextBox { AcceptsReturn = true, AcceptsTab = alone && !_home, TextWrapping = TextWrapping.Wrap, FontSize = _textSize * _size, MinHeight = alone ? 0 : 24 };
        Themed(box, StyleProperty, "BareNotes");
        AutomationProperties.SetName(box, tab.Name + " notes");
        var hint = new TextBlock { FontSize = box.FontSize, Margin = new Thickness(2, 1, 0, 0), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap };
        Themed(hint, TextBlock.ForegroundProperty, "MutedTextBrush");
        _boxes.Add((tab.Key, box, hint));
        Put(tab.Key, box, hint);

        box.TextChanged += (_, _) =>
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_showing) return;
            _typedAt = DateTime.Now;
            HideBar();
            _book.Write(tab.Key, box.Text);
        };
        box.LostKeyboardFocus += (_, _) => _book.Flush(); // before it's written in anywhere else
        box.SelectionChanged += (_, _) => { if (!_showing && Mouse.LeftButton != MouseButtonState.Pressed) OfferMove(tab.Key, box); };
        box.PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(() => OfferMove(tab.Key, box), DispatcherPriority.Input);
        return new Grid { Children = { box, hint } };
    }

    // The note changed somewhere else: here too, with the cursor in the line it was in.
    private void ShowText(string key)
    {
        foreach (var (_, box, hint) in _boxes.Where(b => b.Key == key).ToList()) Put(key, box, hint);
    }

    private void Put(string key, TextBox box, TextBlock hint)
    {
        var text = _book.Read(key);
        box.IsReadOnly = text == null; // typed into an empty box, it would be saved over what's in the file
        hint.Text = text == null ? "Waiting for the folder" : key switch
        {
            NotesBook.General => "Anything that isn't about a project",
            NotesBook.Today => "Anything on your mind",
            _ => NotesBook.IsTopic(key) ? "Notes on this" : "Notes for this project"
        };
        if (text != null && box.Text != text && !(box.Text.Length > 0 && NoteText.Same(box.Text, text)))
        {
            var (before, caret, scrolled) = (box.Text, box.CaretIndex, box.VerticalOffset);
            _showing = true;
            box.Text = text;
            box.CaretIndex = NoteText.Caret(before, caret, text);
            box.ScrollToVerticalOffset(scrolled);
            _showing = false;
        }
        hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Moving lines to another note ----------

    private void OfferMove(string from, TextBox box)
    {
        if (!_boxes.Any(b => b.Box == box)) return;
        if (string.IsNullOrWhiteSpace(box.SelectedText) || !box.IsKeyboardFocusWithin || box.IsReadOnly)
        {
            if (!_barSays) HideBar();
            return;
        }
        var lines = NoteText.Keys(NoteText.TakeLines(box.Text, box.SelectionStart, box.SelectionLength).Taken).Count();
        var row = new WrapPanel();
        row.Children.Add(Say(lines == 1 ? "Move this line to" : $"Move {lines} lines to"));
        foreach (var tab in _book.Tabs(_home).Skip(1).Where(t => t.Key != from).Take(3))
            row.Children.Add(BarButton(tab.Name, "Move to " + tab.Name, () => Move(from, box, tab.Key), Mark(tab)));
        row.Children.Add(BarButton("Other…", "Move to another note", () => Pick(_strip.Add, "Name a topic, or find a project", null, key => { _book.Open(key); Move(from, box, key); })));
        ShowBar(row, says: false);
    }

    private void Move(string from, TextBox box, string to)
    {
        ClosePicker();
        if (to == from || _book.Read(to) is not { } there || _book.Read(from) is not { } here || !NoteText.Same(box.Text, here)) return;
        var (left, taken) = NoteText.TakeLines(box.Text, box.SelectionStart, box.SelectionLength);
        var added = NoteText.AddLines(there, taken);
        // Into the other one first: if anything goes wrong in between it's there twice, not gone.
        _book.Write(to, added);
        _book.Flush();
        _book.Write(from, left);
        _book.Flush();
        if (_on == NotesBook.All && _boxes.All(b => b.Key != to)) DrawPaper();
        Tell("Moved to " + (_book.Describe(to)?.Name ?? "the other note"), () =>
        {
            // Not over anything written since.
            if (!NoteText.Same(_book.Read(from), left) || !NoteText.Same(_book.Read(to), added)) return;
            _book.Write(from, here);
            _book.Flush();
            _book.Write(to, there);
            _book.Flush();
        });
    }

    private void Tell(string what, Action undo)
    {
        var row = new WrapPanel { Children = { Say(what) } };
        row.Children.Add(BarButton("Undo", "Undo: " + what, () => { HideBar(); undo(); }));
        ShowBar(row, says: true);
    }

    private static TextBlock Say(string text) => new() { Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };

    private static Button BarButton(string text, string name, Action does, FrameworkElement? mark = null)
    {
        var words = new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis };
        Themed(words, TextBlock.ForegroundProperty, "AccentBrush");
        var inside = new DockPanel();
        if (mark != null) inside.Children.Add(mark);
        inside.Children.Add(words);
        var button = Quiet(inside, name, new Thickness(8, 4, 8, 4));
        button.Click += (_, _) => does();
        return button;
    }

    private void ShowBar(UIElement inside, bool says)
    {
        var first = _bar == null;
        HideBar();
        _barSays = says;
        _bar = Floating(inside, new Thickness(7, 5, 7, 5));
        _bar.VerticalAlignment = VerticalAlignment.Bottom;
        _bar.HorizontalAlignment = HorizontalAlignment.Center;
        _bar.Margin = new Thickness(10);
        _middle.Children.Add(_bar);
        if (first) Motion.Rise(_bar, 8, Motion.Short);
        if (says) _barGoes.Start();
    }

    private void HideBar()
    {
        _barGoes.Stop();
        _barSays = false;
        if (_bar == null) return;
        _middle.Children.Remove(_bar);
        _bar = null;
    }

    // ---------- Adding a tab ----------

    // The list under + (or "more"): topics and projects, with a box to name a new topic or find one of them. With `only`,
    // just those, and no box.
    private void Pick(Button under, string? ask, List<string>? only, Action<string> picked)
    {
        // A press on the button has put the list away already; the click that follows doesn't bring it back.
        var again = _picker?.PlacementTarget == under || _put.Under == under && DateTime.Now - _put.At < TimeSpan.FromMilliseconds(250);
        ClosePicker();
        _put = default;
        if (again) return;

        var list = new StackPanel();
        var inside = new DockPanel();
        var rows = new List<(Button Row, Action Does)>();
        var at = 0;
        void Light()
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var around = (Border)rows[i].Row.Parent;
                if (i == at && ask != null) Themed(around, Border.BackgroundProperty, "PickedBrush");
                else around.ClearValue(Border.BackgroundProperty);
            }
            if (at < rows.Count) rows[at].Row.BringIntoView();
        }
        void Row(FrameworkElement? mark, string text, string name, bool ticked, Action does)
        {
            var words = new TextBlock { Text = text, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Themed(words, TextBlock.ForegroundProperty, "TextBrush");
            var line = new DockPanel();
            if (mark != null) line.Children.Add(mark);
            if (ticked)
            {
                var tick = Icon("\uE73E", 12);
                Themed(tick, TextBlock.ForegroundProperty, "AccentBrush");
                tick.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(tick, Dock.Right);
                line.Children.Add(tick);
            }
            line.Children.Add(words);
            var button = new Button { Content = line, Padding = new Thickness(8, 6, 8, 6), Focusable = ask == null };
            Themed(button, StyleProperty, "RowButton");
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => does();
            rows.Add((button, does));
            list.Children.Add(new Border { Child = button, CornerRadius = new CornerRadius(6) });
        }
        void Heading(string text)
        {
            var words = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(9, 8, 0, 2) };
            Themed(words, TextBlock.ForegroundProperty, "MutedTextBrush");
            list.Children.Add(words);
        }
        void Fill(string typed)
        {
            list.Children.Clear();
            rows.Clear();
            at = 0;
            var all = only == null ? _book.Choices() : only.Select(_book.Describe).OfType<NoteTab>().Select(t => (Tab: t, Open: false)).ToList();
            if (only == null) all.Insert(0, (_book.Describe(NotesBook.General)!, true));
            // How well it fits: the whole name, how it starts, how a word in it does, or anywhere.
            int Fits(string name) => name.Equals(typed, StringComparison.CurrentCultureIgnoreCase) ? 0
                : name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase) ? 1
                : name.Contains(" " + typed, StringComparison.CurrentCultureIgnoreCase) ? 2 : 3;
            var found = typed.Length == 0 ? all.Where(c => only != null || c.Tab.Key != NotesBook.General).ToList()
                : all.Where(c => c.Tab.Name.Contains(typed, StringComparison.CurrentCultureIgnoreCase)).OrderBy(c => Fits(c.Tab.Name)).ToList();

            void New()
            {
                var plus = Icon("\uE710", 12);
                Themed(plus, TextBlock.ForegroundProperty, "AccentBrush");
                plus.Margin = new Thickness(0, 0, 9, 0);
                DockPanel.SetDock(plus, Dock.Left);
                Row(plus, typed.Length == 0 ? "New note" : $"New note: {typed}", "New note", false, () =>
                {
                    if (_book.NewTopic(typed) is { } key) { picked(key); return; }
                    ClosePicker();
                    ShowBar(Say("The folder's away. Try again in a moment"), says: true);
                });
            }
            var exact = found.Any(c => c.Tab.Name.Equals(typed, StringComparison.CurrentCultureIgnoreCase));
            if (only == null && (typed.Length == 0 || found.Count == 0)) New();
            bool? projects = null;
            foreach (var (tab, open) in found)
            {
                if (only == null && typed.Length == 0 && projects != NotesBook.IsProject(tab.Key))
                {
                    projects = NotesBook.IsProject(tab.Key);
                    Heading(projects == true ? "Projects" : "Topics");
                }
                Row(Mark(tab), tab.Name, "Add " + tab.Name, open, () => picked(tab.Key));
            }
            if (only == null && typed.Length > 0 && found.Count > 0 && !exact) New();
            Light();
        }

        if (ask != null)
        {
            var box = new TextBox { FontSize = 14, Padding = new Thickness(8, 6, 8, 6), MaxLength = TopicNotes.LongestName, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(box, "Name a topic, or find a project");
            var hint = new TextBlock { Text = ask, FontSize = 14, IsHitTestVisible = false, Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Themed(hint, TextBlock.ForegroundProperty, "MutedTextBrush");
            box.TextChanged += (_, _) =>
            {
                hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Fill(box.Text.Trim());
            };
            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Down or Key.Up && rows.Count > 0) at = (at + (e.Key == Key.Down ? 1 : rows.Count - 1)) % rows.Count;
                else if (e.Key == Key.Enter && at < rows.Count) { rows[at].Does(); e.Handled = true; return; }
                else return;
                Light();
                e.Handled = true;
            };
            var asked = new Grid { Margin = new Thickness(0, 0, 0, 4), Children = { box, hint } };
            DockPanel.SetDock(asked, Dock.Top);
            inside.Children.Add(asked);
            Dispatcher.BeginInvoke(() => box.Focus(), DispatcherPriority.Input);
        }
        inside.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = list, MaxHeight = 330 });
        Fill("");

        var card = Floating(inside, new Thickness(6));
        card.Width = 290;
        card.Margin = new Thickness(14, 4, 14, 18); // the shadow's room
        var picker = _picker = new Popup { Child = card, PlacementTarget = under, Placement = PlacementMode.Bottom, HorizontalOffset = -14, StaysOpen = false, AllowsTransparency = true };
        picker.Closed += (_, _) =>
        {
            Children.Remove(picker);
            if (_picker != picker) return;
            _picker = null;
            _put = (under, DateTime.Now);
        };
        Children.Add(picker); // in the page, so it has its theme and size
        picker.IsOpen = true;
        Motion.Rise(card, -6, Motion.Short);
    }

    private void ClosePicker()
    {
        if (_picker is not { } picker) return;
        _picker = null;
        picker.IsOpen = false;
        Children.Remove(picker);
    }

    // ---------- Bits ----------

    // A card over the page. Its shadow is a layer of its own: on the card itself it would blur the words.
    private static Border Floating(UIElement inside, Thickness padding)
    {
        var shadow = new Border { Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Direction = 270, Opacity = 0.35 } };
        var card = new Border { Child = inside, Padding = padding, BorderThickness = new Thickness(1) };
        foreach (var layer in new[] { shadow, card })
        {
            Themed(layer, Border.BackgroundProperty, "PanelBrush");
            Themed(layer, Border.CornerRadiusProperty, "RowRadius");
        }
        Themed(card, Border.BorderBrushProperty, "AccentBrush");
        return new Border { Child = new Grid { Children = { shadow, card } } };
    }

    private static TextBlock Icon(string glyph, double size)
    {
        var icon = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        Themed(icon, StyleProperty, "IconGlyph");
        return icon;
    }

    // Leaves the cursor where it is: what's selected in a note stays selected.
    private static Button Quiet(UIElement inside, string name, Thickness padding)
    {
        var button = new Button { Content = inside, Padding = padding, Focusable = false };
        Themed(button, StyleProperty, "QuietButton");
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static void Themed(FrameworkElement element, DependencyProperty property, string key) => element.SetResourceReference(property, key);

    private static IEnumerable<T> Within<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T it) yield return it;
            foreach (var inner in Within<T>(child)) yield return inner;
        }
    }

    // Asks for the same height whichever tab is open, so the page under it doesn't jump: `Tall`, or what today's notes
    // need with the earlier ones under them. The rest scrolls. It takes whatever more it's given.
    private sealed class Steady(FrameworkElement? today) : Decorator
    {
        private const double Most = 380;
        private double _today;
        public double Tall { get; set; } = 240;

        protected override Size MeasureOverride(Size room)
        {
            if (today?.IsDescendantOf(this) == true) _today = Math.Min(Most, base.MeasureOverride(new Size(room.Width, double.PositiveInfinity)).Height);
            var tall = Math.Min(room.Height, Math.Max(Tall, _today));
            return new Size(base.MeasureOverride(new Size(room.Width, tall)).Width, tall);
        }
    }

    // The tabs, then "3 more", then +. Long names get shorter first; tabs that still don't fit are left out, but never the
    // one that's open.
    private sealed class TabStrip : Panel
    {
        private const double Least = 106, Gap = 3, MoreWide = 82;
        private readonly TextBlock _moreText = new() { FontSize = 13.5 };
        private List<(string Key, FrameworkElement Tab)> _tabs = new();
        private string _on = "";
        private double[] _widths = [];
        private int _told = -1;
        private double[] _lefts = [];
        private Dictionary<string, double>? _seen; // where they were on screen when a drag ended: they glide on from there

        public event Action<List<string>>? Sorted; // the ones that can be, as they're in the row now
        public Button More { get; }
        public Button Add { get; }
        public IEnumerable<string> Unseen => _tabs.Where((_, i) => i < _widths.Length && _widths[i] == 0).Select(t => t.Key);

        public TabStrip()
        {
            var arrow = Icon("\uE70D", 9);
            Themed(_moreText, TextBlock.ForegroundProperty, "MutedTextBrush");
            Themed(arrow, TextBlock.ForegroundProperty, "MutedTextBrush");
            arrow.Margin = new Thickness(6, 1, 0, 0);
            More = Quiet(new StackPanel { Orientation = Orientation.Horizontal, Children = { _moreText, arrow } }, "More notes", new Thickness(7, 5, 7, 5));
            Add = Quiet(Icon("\uE710", 13), "Add a note", new Thickness(8, 6, 8, 6));
            Add.ToolTip = "Add a note: on any topic, or a project's (Ctrl+T)";
            Children.Add(More);
            Children.Add(Add);

            PreviewMouseLeftButtonDown += (_, e) =>
            {
                _pressed = null;
                if (_dragged != null || e.OriginalSource is not DependencyObject on) return;
                _pressed = _tabs.Where(t => NotesBook.CanSort(t.Key) && t.Tab is not TextBox && t.Tab.IsAncestorOf(on)).Select(t => t.Key).FirstOrDefault();
                _at = _pointer(this).X;
            };
            PreviewMouseMove += (_, _) =>
            {
                if (_dragged != null) Follow();
                else if (_pressed != null && _held() && Math.Abs(_pointer(this).X - _at) >= 5) PickUp();
            };
            PreviewMouseLeftButtonUp += (_, e) =>
            {
                _pressed = null;
                if (_dragged == null) return;
                PutDown(land: true);
                e.Handled = true;
            };
            LostMouseCapture += (_, _) => PutDown(land: false);
        }

        // ---------- Dragging a tab to another place ----------
        // It follows the pointer, the others make room, and letting go puts it there. Esc puts it back.

        // Where the pointer is, and whether its button is down. Checks put their own here.
        private static Func<IInputElement, Point> _pointer = Mouse.GetPosition;
        private static Func<bool> _held = () => Mouse.LeftButton == MouseButtonState.Pressed;
        private static Func<UIElement, bool> _hold = strip => strip.CaptureMouse();

        private string? _pressed;
        private double _at, _grab;
        private FrameworkElement? _dragged;
        private int[] _row = []; // the tabs that can be sorted and are shown, by their place in _tabs
        private int _from, _to;  // in _row
        private Window? _window;

        private void PickUp()
        {
            _row = Enumerable.Range(0, _tabs.Count).Where(i => NotesBook.CanSort(_tabs[i].Key) && i < _widths.Length && _widths[i] > 0).ToArray();
            _from = _to = Array.FindIndex(_row, i => _tabs[i].Key == _pressed);
            _pressed = null;
            if (_from < 0 || _row.Length < 2 || !_hold(this)) return; // taken from the button under it, so it isn't a click any more
            _dragged = _tabs[_row[_from]].Tab;
            _grab = _at - _lefts[_row[_from]];
            SetZIndex(_dragged, 1);
            if (_dragged is Border look && _tabs[_row[_from]].Key != _on) Themed(look, Border.BackgroundProperty, "CardHoverBrush");
            Cursor = Cursors.SizeWE;
            _window = Window.GetWindow(this);
            if (_window != null) _window.PreviewKeyDown += Escape;
            Follow();
        }

        private void Follow()
        {
            var (mine, first, last) = (_row[_from], _row[0], _row[^1]);
            var left = Math.Clamp(_pointer(this).X - _grab, _lefts[first], _lefts[last] + _widths[last] - _widths[mine]);
            Motion.Hold(_dragged!, left - _lefts[mine], across: true);

            // Past another's middle with its front edge, it has that one's place: a wide one gets to the ends as well.
            double Middle(int i) => _lefts[i] + _widths[i] / 2;
            var to = _from - _row[.._from].Count(i => left < Middle(i)) + _row[(_from + 1)..].Count(i => left + _widths[mine] > Middle(i));
            if (to == _to) return;
            _to = to;
            for (var i = 0; i < _row.Length; i++)
                if (i != _from) Motion.Glide(_tabs[_row[i]].Tab, (i > _from && i <= _to ? -1 : i < _from && i >= _to ? 1 : 0) * (_widths[mine] + Gap), across: true);
        }

        private void PutDown(bool land)
        {
            if (_dragged is not { } dragged) return;
            _dragged = null;
            if (_window != null) _window.PreviewKeyDown -= Escape;
            _window = null;
            ReleaseMouseCapture();
            ClearValue(CursorProperty);
            dragged.ClearValue(ZIndexProperty);
            if (dragged is Border look && _tabs[_row[_from]].Key != _on) look.ClearValue(Border.BackgroundProperty);
            _seen = _row.ToDictionary(i => _tabs[i].Key, i => _lefts[i] + Motion.Offset(_tabs[i].Tab).X);
            foreach (var i in _row) Motion.Hold(_tabs[i].Tab, 0, across: true);
            InvalidateArrange();
            if (!land || _to == _from) return;
            var now = _row.Select(i => _tabs[i].Key).ToList();
            var key = now[_from];
            now.RemoveAt(_from);
            now.Insert(_to, key);
            Sorted?.Invoke(now);
        }

        private void Escape(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            PutDown(land: false);
            e.Handled = true;
        }

        public void Show(List<(string, FrameworkElement)> tabs, string on)
        {
            PutDown(land: false); // the row's another one now
            var had = _tabs.Select(t => t.Key).ToHashSet();
            foreach (var (_, old) in _tabs) Children.Remove(old);
            (_tabs, _on) = (tabs, on);
            for (var i = 0; i < _tabs.Count; i++) Children.Insert(i, _tabs[i].Tab);
            if (had.Count > 0) foreach (var (key, tab) in _tabs.Where(t => !had.Contains(t.Key))) Motion.SlideFrom(tab, -14, 0);
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size room)
        {
            var free = new Size(double.PositiveInfinity, room.Height);
            foreach (UIElement child in Children) child.Measure(free);
            _widths = _tabs.Select(t => Math.Ceiling(t.Tab.DesiredSize.Width)).ToArray();
            var space = room.Width - Add.DesiredSize.Width;
            double Sum() => _widths.Where(w => w > 0).Sum(w => w + Gap);

            if (Sum() > space)
            {
                var full = _widths.ToArray();
                Shorten(space);
                if (Sum() > space)
                {
                    space -= MoreWide;
                    var used = _widths[Math.Max(0, _tabs.FindIndex(t => t.Key == _on))] + Gap;
                    var over = false;
                    for (var i = 0; i < _widths.Length; i++)
                    {
                        if (_tabs[i].Key == _on) continue;
                        if (!over && used + _widths[i] + Gap <= space) used += _widths[i] + Gap;
                        else (_widths[i], over) = (0, true);
                    }
                    for (var i = 0; i < _widths.Length; i++) if (_widths[i] > 0) _widths[i] = full[i];
                    Shorten(space); // what's left over goes to the names that are still there
                }
                for (var i = 0; i < _tabs.Count; i++) if (_widths[i] > 0) _tabs[i].Tab.Measure(new Size(_widths[i], room.Height));
            }
            var tall = Children.Cast<UIElement>().Max(c => c.DesiredSize.Height);
            return new Size(double.IsInfinity(room.Width) ? Sum() + Add.DesiredSize.Width : room.Width, tall);

            // The open one's name is the last to go.
            void Shorten(double to)
            {
                Cut(to, _tabs.FindIndex(t => t.Key == _on));
                Cut(to, -1);
            }

            void Cut(double to, int but)
            {
                var names = Enumerable.Range(0, _widths.Length).Where(i => _widths[i] > Least && i != but).ToList();
                // The longest first: down to the same width, so a short name isn't cut for a long one.
                while (names.Count > 0 && Sum() > to)
                {
                    var share = (to - _widths.Where((w, i) => w > 0 && !names.Contains(i)).Sum(w => w + Gap)) / names.Count - Gap;
                    var fits = names.Where(i => _widths[i] <= share).ToList();
                    if (fits.Count > 0) { names = names.Except(fits).ToList(); continue; }
                    foreach (var i in names) _widths[i] = Math.Max(Least, Math.Floor(share));
                    break;
                }
            }
        }

        protected override Size ArrangeOverride(Size room)
        {
            var x = 0.0;
            var seen = _seen;
            _seen = null;
            _lefts = new double[_tabs.Count];
            for (var i = 0; i < _tabs.Count; i++)
            {
                var tab = _tabs[i].Tab;
                _lefts[i] = x;
                tab.Visibility = _widths[i] > 0 ? Visibility.Visible : Visibility.Hidden;
                tab.Arrange(new Rect(x, 0, _widths[i], room.Height));
                if (seen != null && _widths[i] > 0 && seen.TryGetValue(_tabs[i].Key, out var was)) Motion.SlideFrom(tab, was - x, 0);
                if (_widths[i] > 0) x += _widths[i] + Gap;
            }
            var unseen = Unseen.Count();
            More.Visibility = unseen > 0 ? Visibility.Visible : Visibility.Hidden;
            More.Arrange(new Rect(x, 0, unseen > 0 ? MoreWide : 0, room.Height));
            if (unseen > 0) x += MoreWide;
            Add.Arrange(new Rect(x, 0, Add.DesiredSize.Width, room.Height));
            if (unseen != _told)
            {
                _told = unseen;
                Dispatcher.BeginInvoke(() => _moreText.Text = $"{_told} more", DispatcherPriority.Render);
            }
            return room;
        }
    }
}
