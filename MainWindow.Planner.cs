using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Views;

namespace BijouHub;

// Blocking out the day: the tasks beside the calendar's grid, dragged onto it (or clicked, for the
// next free hour), what a block can do, and the card that says when one starts.
public partial class MainWindow
{
    private const int TrayShown = 8;

    // Beside a day there's always room; beside a week only on a wide window.
    private bool TrayFits => _calMode == CalendarMode.Day || (_calMode == CalendarMode.Week && _calendarFit.Roomy);

    private void ToggleTray()
    {
        _trayHidden = !_trayHidden;
        var settings = _settingsStore.Load();
        settings.PlanTrayHidden = _trayHidden;
        _settingsStore.Save(settings);
        RefreshCalendarPage();
    }

    // How long to set aside: what the task's daily pace asks for, else an hour.
    private int BlockMinutes(DailyGoal goal) =>
        _paces.FirstOrDefault(p => p.Key == goal.StableKey) is { Rhythm: PaceRhythm.Daily } pace ? Math.Clamp(pace.Minutes, 15, 240) : DayPlanner.DefaultMinutes;

    private string BlockColor(DailyGoal goal) => ProjectColor(goal.ProjectId) ?? EventPalette.Colors[0];

    // ---------- The tasks beside the day ----------

    private FrameworkElement BuildTaskTray()
    {
        var day = _calDay.Date;
        var today = day == DateTime.Today;
        var placed = _events.Where(e => e.Start.Date == day && e.TaskKey != null).Select(e => e.TaskKey!).ToHashSet();
        var open = _dailyGoals.Where(g => !g.Done && !placed.Contains(g.StableKey)).ToList();
        var first = open.Where(g => today ? OnMyDay(g) : g.Due == DueText.Key(day)).ToList();
        var rest = open.Except(first).OrderBy(g => g.Starred ? 0 : 1).ToList();

        var list = new StackPanel();
        if (day < DateTime.Today)
        {
            list.Children.Add(TrayNote("That day is behind you. Pick today or later to plan it."));
        }
        else
        {
            list.Children.Add(TrayNote(open.Count == 0 ? "Every task has its time." : "Drag one onto the day, or click it for the next free hour."));
            AddTraySection(list, today ? "My Day" : "Due this day", first, first.Count);
            AddTraySection(list, first.Count > 0 ? "Everything else" : "Your tasks", rest, TrayShown);
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "TaskTray");
        return scroll;
    }

    private void AddTraySection(StackPanel list, string title, List<DailyGoal> goals, int shown)
    {
        if (goals.Count == 0) return;
        var heading = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, list.Children.Count > 1 ? 14 : 0, 0, 6) };
        Themed(heading, TextBlock.ForegroundProperty, "MutedTextBrush");
        list.Children.Add(heading);
        foreach (var goal in goals.Take(shown)) list.Children.Add(TrayCard(goal));
        if (goals.Count <= shown) return;
        var more = new Button { Content = $"{goals.Count - shown} more", HorizontalAlignment = HorizontalAlignment.Left };
        Themed(more, StyleProperty, "QuietButton");
        more.Click += (_, _) =>
        {
            list.Children.Remove(more);
            foreach (var goal in goals.Skip(shown)) list.Children.Add(TrayCard(goal));
        };
        list.Children.Add(more);
    }

    private static TextBlock TrayNote(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 14) };
        Themed(note, TextBlock.ForegroundProperty, "MutedTextBrush");
        return note;
    }

    // A task to put on the day: a button (so it can be clicked, or reached with Tab) that can be dragged too.
    private Button TrayCard(DailyGoal goal)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = HexBrush(BlockColor(goal)), Margin = new Thickness(0, 5, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        var title = new TextBlock { Text = goal.Text, FontSize = 14.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 54 };
        Themed(title, TextBlock.ForegroundProperty, "TextBrush");
        var words = new StackPanel { Children = { title } };
        var under = string.Join("  ·  ", new[] { goal.ProjectName, BlockMinutes(goal) is var m && m != DayPlanner.DefaultMinutes ? DurationText.Format(m) : null }.Where(t => !string.IsNullOrEmpty(t)));
        if (under.Length > 0)
        {
            var line = new TextBlock { Text = under, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            Themed(line, TextBlock.ForegroundProperty, "MutedTextBrush");
            words.Children.Add(line);
        }

        var face = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 8, 7), Child = new DockPanel { Children = { dot, words } } };
        Themed(face, Border.BackgroundProperty, "CardBrush");
        Themed(face, Border.BorderBrushProperty, "SoftBorderBrush");
        face.MouseEnter += (_, _) => Themed(face, Border.BorderBrushProperty, "AccentBrush");
        face.MouseLeave += (_, _) => Themed(face, Border.BorderBrushProperty, "SoftBorderBrush");
        var card = new Button
        {
            Content = face, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
        };
        System.Windows.Automation.AutomationProperties.SetName(card, "Block out time for " + goal.Text);
        card.Click += (_, _) => BlockOut(goal, _calDay);

        Point? down = null;
        card.PreviewMouseLeftButtonDown += (_, e) => down = e.GetPosition(card);
        card.PreviewMouseLeftButtonUp += (_, _) => down = null;
        card.PreviewMouseMove += (_, e) =>
        {
            if (down is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(card);
            if (Math.Abs(at.X - from.X) < 5 && Math.Abs(at.Y - from.Y) < 5) return;
            down = null;
            card.Opacity = 0.45;
            card.ReleaseMouseCapture(); // or letting go would count as a click on it
            DragDrop.DoDragDrop(card, new DataObject(typeof(DailyGoal), goal), DragDropEffects.Copy);
            card.Opacity = 1;
            e.Handled = true;
        };
        return card;
    }

    // Where a dragged task would go: its top edge at the pointer.
    private (int Day, int Start, int End)? DropSpot(DragEventArgs e, out DailyGoal? goal)
    {
        goal = e.Data.GetData(typeof(DailyGoal)) as DailyGoal;
        if (goal == null || _surface == null || _geometry == null) return null;
        var at = e.GetPosition(_surface);
        var minutes = BlockMinutes(goal);
        var start = Math.Min(_geometry.MinuteAt(at.Y, Snap.Nearest), 24 * 60 - minutes);
        return (_geometry.DayAt(at.X), start, start + minutes);
    }

    private void Surface_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (DropSpot(e, out var goal) is not { } spot) return;
        e.Effects = DragDropEffects.Copy;
        ShowGhost(new GestureState(GestureKind.Create, null, spot.Day, spot.Start, spot.End), BlockColor(goal!));
    }

    private void Surface_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        RemoveGhost();
        if (DropSpot(e, out var goal) is not { } spot) return;
        var day = _gridDays[spot.Day];
        var block = DayPlanner.Block(goal!, day.AddMinutes(spot.Start), day.AddMinutes(spot.End), BlockColor(goal!));
        AddBlocks(new[] { block }, $"Blocked out {Clock(block.Start)} to {Clock(block.End)}");
    }

    // ---------- What a block can do ----------

    private DailyGoal? TaskOf(CalendarEvent ev) => ev.TaskKey == null ? null : _dailyGoals.FirstOrDefault(g => g.StableKey == ev.TaskKey);

    // Works on what a block is for: to the end of the block if it's on now, else for as long as it is.
    private async Task StartBlock(CalendarEvent ev)
    {
        var now = DateTime.Now;
        var minutes = ev.Start <= now && ev.End > now ? (int)Math.Ceiling((ev.End - now).TotalMinutes) : ev.Minutes;
        var task = TaskOf(ev);
        await StartOn(task is { Done: false } ? task : null, _projects.FirstOrDefault(p => p.Id == ev.ProjectId), Math.Max(5, minutes));
    }

    // The editor's row of actions for a block that's there already.
    private FrameworkElement BuildEventActions(CalendarEvent ev)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        var start = new Button { Content = "Start working", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(start, "Start working on this block");
        start.Click += async (_, _) =>
        {
            _editEvent = null;
            _eventEditorPanel = null;
            await StartBlock(ev);
        };
        row.Children.Add(start);
        if (TaskOf(ev) is { } task)
        {
            var done = new CheckBox { Content = "Task done", IsChecked = task.Done, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(done, "Task done");
            done.Checked += (_, _) => task.Done = true;
            done.Unchecked += (_, _) => task.Done = false;
            row.Children.Add(done);
        }
        return row;
    }

    private void Surface_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_gesture == null || _surface == null) return;
        var at = e.GetPosition(_surface);
        if (_gesture.HitTest(at.X, at.Y, out var item) == GridTarget.Empty || _events.FirstOrDefault(x => x.Id == item!.Id) is not { } ev) return;
        e.Handled = true;

        var menu = new ContextMenu { PlacementTarget = _surface };
        void Add(string header, Action click)
        {
            var entry = new MenuItem { Header = header };
            entry.Click += (_, _) => click();
            menu.Items.Add(entry);
        }
        Add("Start working on it", () => _ = StartBlock(ev));
        if (TaskOf(ev) is { } task) Add(task.Done ? "Task isn't done after all" : "Mark the task done", () => task.Done = !task.Done);
        menu.Items.Add(new Separator());
        Add("Copy to the next day", () => CopyBlock(ev, 1));
        Add("Copy to next week", () => CopyBlock(ev, 7));
        Add("Edit", () => OpenEventEditor(ev.Clone(), false));
        menu.Items.Add(new Separator());
        Add("Delete", () => RemoveEvent(ev));
        menu.IsOpen = true;
    }

    private void CopyBlock(CalendarEvent ev, int days)
    {
        var copy = ev.Clone();
        copy.Id = Guid.NewGuid().ToString();
        copy.Start = ev.Start.AddDays(days);
        copy.End = ev.End.AddDays(days);
        AddBlocks(new[] { copy }, $"Copied to {DueText.DayLabel(copy.Start.Date, DateTime.Today)}, {Clock(copy.Start)}");
    }

    // ---------- "It's time for…" ----------

    private bool _blockReminders = true;
    private readonly Dictionary<string, DateTime> _snoozedBlocks = new();

    private void CheckBlocks(DateTime since, DateTime now)
    {
        TakeCalendarNews();
        var due = DayPlanner.Starting(_events, since, now)
            .Concat(_events.Where(e => _snoozedBlocks.TryGetValue(e.Id, out var at) && at <= now)).Distinct().ToList();
        foreach (var block in due)
        {
            _snoozedBlocks.Remove(block.Id);
            if (!_blockReminders || block.End <= now || TaskOf(block) is { Done: true }) continue;
            if (IsSessionActive && _activeTask != null && _activeTask == TaskOf(block)) continue; // on it already
            ShowBlockReminder(block);
        }
    }

    private void ShowBlockReminder(CalendarEvent block)
    {
        SoundFx.Play(SoundFx.Reminder);
        var card = new ReminderWindow(block.Title.Length == 0 ? "(No title)" : block.Title, $"{Clock(block.Start)} to {Clock(block.End)}", done: "Start", snooze: "In 10 min");
        card.DoneRequested += () =>
        {
            BringToFront();
            _ = StartBlock(block);
        };
        card.SnoozeRequested += () => _snoozedBlocks[block.Id] = DateTime.Now.AddMinutes(10);
        ShowCard(card);
    }
}
