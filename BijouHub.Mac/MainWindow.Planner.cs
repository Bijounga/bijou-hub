using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using BijouHub.Mac.Views;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Mac;

// Blocking out the day: the tasks beside the calendar's grid, dragged onto it (or clicked, for the
// next free hour), what a block can do, and the card that says when one starts. Same behavior as Windows.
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

    private Control BuildTaskTray()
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
            AddTraySection(list, today ? "MY DAY" : "DUE THIS DAY", first, first.Count);
            AddTraySection(list, first.Count > 0 ? "EVERYTHING ELSE" : "YOUR TASKS", rest, TrayShown);
        }
        var scroll = new ScrollViewer { Content = list };
        Avalonia.Automation.AutomationProperties.SetAutomationId(scroll, "TaskTray");
        return scroll;
    }

    private void AddTraySection(StackPanel list, string title, List<DailyGoal> goals, int shown)
    {
        if (goals.Count == 0) return;
        list.Children.Add(new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, list.Children.Count > 1 ? 14 : 0, 0, 6), Foreground = Brush("MutedTextBrush") });
        foreach (var goal in goals.Take(shown)) list.Children.Add(TrayCard(goal));
        if (goals.Count <= shown) return;
        var more = new Button { Content = $"{goals.Count - shown} more", Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Left };
        more.Click += (_, _) =>
        {
            list.Children.Remove(more);
            foreach (var goal in goals.Skip(shown)) list.Children.Add(TrayCard(goal));
        };
        list.Children.Add(more);
    }

    private TextBlock TrayNote(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 14), Foreground = Brush("MutedTextBrush") };

    // A task to put on the day: a button (so it can be clicked, or reached with Tab) that can be dragged too.
    private Button TrayCard(DailyGoal goal)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Fill = HexBrush(BlockColor(goal)), Margin = new Thickness(0, 5, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(dot, Dock.Left);
        var words = new StackPanel { Children = { new TextBlock { Text = goal.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 3 } } };
        var under = string.Join("  ·  ", new[] { goal.ProjectName, BlockMinutes(goal) is var m && m != DayPlanner.DefaultMinutes ? DurationText.Format(m) : null }.Where(t => !string.IsNullOrEmpty(t)));
        if (under.Length > 0) words.Children.Add(new TextBlock { Text = under, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("MutedTextBrush") });

        var card = new Button { Content = new DockPanel { Children = { dot, words } }, Classes = { "row", "traycard" }, Margin = new Thickness(0, 0, 0, 5) };
        Avalonia.Automation.AutomationProperties.SetName(card, "Block out time for " + goal.Text);
        card.Click += (_, _) => BlockOut(goal, _calDay);

        // The button keeps the pointer for itself, so its presses and moves are watched on the way in.
        Point? down = null;
        card.AddHandler(PointerPressedEvent, (_, e) => down = e.GetCurrentPoint(card).Properties.IsLeftButtonPressed ? e.GetPosition(card) : null, RoutingStrategies.Tunnel);
        card.AddHandler(PointerReleasedEvent, (_, _) => down = null, RoutingStrategies.Tunnel);
        card.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (down is not { } from || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            var at = e.GetPosition(card);
            if (Math.Abs(at.X - from.X) < 5 && Math.Abs(at.Y - from.Y) < 5) return;
            down = null;
            card.Opacity = 0.45;
            var data = new DataObject();
            data.Set(GoalDragFormat, goal.Id);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy); // takes the pointer, so letting go isn't a click on the card
            card.Opacity = 1;
        }, RoutingStrategies.Tunnel);
        return card;
    }

    // Where a dragged task would go: its top edge at the pointer.
    private (int Day, int Start, int End)? DropSpot(DragEventArgs e, out DailyGoal? goal)
    {
        goal = e.Data.Get(GoalDragFormat) is string id ? _dailyGoals.FirstOrDefault(g => g.Id == id) : null;
        if (goal == null || _surface == null || _geometry == null) return null;
        var at = e.GetPosition(_surface);
        var minutes = BlockMinutes(goal);
        var start = Math.Min(_geometry.MinuteAt(at.Y, Snap.Nearest), 24 * 60 - minutes);
        return (_geometry.DayAt(at.X), start, start + minutes);
    }

    private void Surface_DragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (DropSpot(e, out var goal) is not { } spot) return;
        e.DragEffects = DragDropEffects.Copy;
        ShowGhost(new GestureState(GestureKind.Create, null, spot.Day, spot.Start, spot.End), BlockColor(goal!));
    }

    private void Surface_Drop(object? sender, DragEventArgs e)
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
    private Control BuildEventActions(CalendarEvent ev)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        var start = new Button { Content = "Start working", Padding = new Thickness(12, 6), Margin = new Thickness(0, 0, 10, 0) };
        Avalonia.Automation.AutomationProperties.SetName(start, "Start working on this block");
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
            Avalonia.Automation.AutomationProperties.SetName(done, "Task done");
            done.IsCheckedChanged += (_, _) => task.Done = done.IsChecked == true;
            row.Children.Add(done);
        }
        return row;
    }

    private void Surface_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_gesture == null || _surface == null || !e.TryGetPosition(_surface, out var at)) return;
        if (_gesture.HitTest(at.X, at.Y, out var item) == GridTarget.Empty || _events.FirstOrDefault(x => x.Id == item!.Id) is not { } ev) return;
        e.Handled = true;

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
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
        menu.Open(_surface);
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
        Mac.Services.SoundFx.Play(Mac.Services.SoundFx.Reminder);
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
