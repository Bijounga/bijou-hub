using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using BijouHub.Mac.Controls;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Mac;

// The top of Home: one thing to do now with a button that starts it (or the session that's running),
// the day's blocks from the calendar, and the sections below that fold away. Same behavior as Windows.
public partial class MainWindow
{
    private NextUp _next = new(NextUpKind.Nothing, "");

    // ---------- Next up ----------

    private void RefreshNextUp()
    {
        if (!HomePanel.IsVisible) return;
        if (IsSessionActive)
        {
            ShowSessionCard();
            return;
        }

        var now = DateTime.Now;
        _next = NextUp.Pick(_dailyGoals, _events, _projects, now, LeadVideos());
        NextUpLabel.Text = _next.Kind switch { NextUpKind.Block => "NOW", NextUpKind.Nothing => "TODAY", _ => "NEXT UP" };
        SetNextUpTitle(_next.Title);
        SetLine(NextUpDetail, _next.Detail);
        SetNextUpThen(_next.Then == null ? null : "Then  " + _next.Then, clock: false);
        SetNextUpButton(_next.Kind != NextUpKind.Nothing ? "Start" : _next.DayDone ? "Plan tomorrow" : "Pick a task", _next.Kind != NextUpKind.Nothing);
        NextUpDone.IsVisible = _next.Task != null;
        SetNextUpProgress(_next.Block is { } block ? (now - block.Start) / (block.End - block.Start) : null);
    }

    private void ShowSessionCard()
    {
        NextUpLabel.Text = "WORKING ON";
        SetNextUpTitle(_activeTask?.Text ?? _activeProject?.Name ?? _activeMode?.Name ?? "Session");
        SetLine(NextUpDetail, _activeTask != null ? _activeProject?.Name ?? _activeMode?.Name : null);
        SetNextUpButton("Open timer", false);
        NextUpDone.IsVisible = _activeTask != null;
        UpdateNextUpClock();
    }

    // The running session's time on the card. Every second, so it only touches the time.
    private void UpdateNextUpClock()
    {
        if (!IsSessionActive) return;
        SetNextUpThen(_paused ? TimerDisplay + "  ·  Paused" : TimerDisplay, clock: true);
        SetNextUpProgress(_targetMinutes is int target ? _activeSeconds / (target * 60.0) : null);
    }

    // What to offer when nothing's picked: each channel's main video, and the one last worked on, the most recent first.
    private List<Project> LeadVideos()
    {
        var worked = _logService.GetAll().Where(r => r.ProjectId != null).GroupBy(r => r.ProjectId!).ToDictionary(g => g.Key, g => g.Max(r => r.StartTime));
        DateTime Last(Project p) => worked.TryGetValue(p.Id, out var at) ? at : DateTime.MinValue;
        var latest = _projects.Where(p => Last(p) > DateTime.Today.AddDays(-14)).MaxBy(Last);
        return _projects.Where(p => p.IsMain || p == latest).OrderByDescending(Last).ToList();
    }

    private void SetNextUpTitle(string title)
    {
        if (NextUpTitle.Text == title) return;
        NextUpTitle.Text = title;
        _ = Appear(260).RunAsync(NextUpTitle);
    }

    // The card's last line: what comes after, small, or the running time, big enough to read across the room.
    private void SetNextUpThen(string? text, bool clock)
    {
        SetLine(NextUpThen, text);
        NextUpThen.Classes.Set("clock", clock);
    }

    private static void SetLine(TextBlock line, string? text)
    {
        if (line.Text != (text ?? "")) line.Text = text ?? "";
        line.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void SetNextUpButton(string label, bool play)
    {
        if (NextUpStart.Tag as string == label) return;
        NextUpStart.Tag = label;
        Avalonia.Automation.AutomationProperties.SetName(NextUpStart, label);
        NextUpStart.Content = !play ? label : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 9,
            Children =
            {
                new LineIcon { Kind = "play", Width = 12, Height = 12, Filled = true, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
            }
        };
    }

    private double _nextUpShown;

    private void SetNextUpProgress(double? fraction)
    {
        NextUpTrack.IsVisible = fraction != null;
        var to = Math.Clamp(fraction ?? 0, 0, 1);
        if (Math.Abs(_nextUpShown - to) <= 0.0005) return;
        _nextUpShown = to;
        NextUpTrack.RenderTransform = TransformOperations.Parse($"scaleX({to.ToString("0.####", CultureInfo.InvariantCulture)})"); // glides there (see its Transitions)
    }

    private async void NextUpStart_Click(object? sender, RoutedEventArgs e)
    {
        if (IsSessionActive) ShowSession();
        else if (_next.Kind != NextUpKind.Nothing) await StartOn(_next.Task, _next.Project, _next.Minutes(DateTime.Now));
        else if (_next.DayDone) SetDayView(DayView.Tomorrow);
        else OpenSuggestions();
    }

    private void NextUpDone_Click(object? sender, RoutedEventArgs e)
    {
        if (IsSessionActive) SessionTask_Done();
        else if (_next.Task is { } task) task.Done = true;
        UpdateDailyProgress();
    }

    // ---------- Today's plan ----------

    private void PlanDay_Click(object? sender, RoutedEventArgs e) => ShowCalendar(DateTime.Today, CalendarMode.Day);

    private void RefreshPlan()
    {
        if (!HomePanel.IsVisible) return;
        var now = DateTime.Now;
        var today = now.Date;
        var blocks = _events.Where(e => e.Start < today.AddDays(1) && e.End > today)
            .Select(e => (e.Start, e.End, Event: (CalendarEvent?)e, Task: _dailyGoals.FirstOrDefault(g => g.StableKey == e.TaskKey)));
        // A task due at a time of day, until that time: after it, it's My Day's to nag about. Not if it has time set aside before that.
        var timed = _dailyGoals.Where(g => !g.Done && g.DueAt is { } at && at.Date == today && at >= now && !_events.Any(e => e.TaskKey == g.StableKey && e.Start.Date == today && e.End <= at)).Select(g => (Start: g.DueAt!.Value, End: g.DueAt!.Value, Event: (CalendarEvent?)null, Task: (DailyGoal?)g));
        var plan = blocks.Concat(timed).OrderBy(b => b.Start).ToList();

        PlanList.Children.Clear();
        // The morning's blocks don't need reading again by the evening: they go down to one line.
        var over = plan.Where(b => b.Event != null && b.End <= now).ToList();
        if (over.Count > 1)
        {
            PlanList.Children.Add(PlanNote($"{over.Count} earlier today"));
            plan.RemoveAll(over.Contains);
        }
        foreach (var (start, end, ev, task) in plan) PlanList.Children.Add(PlanRow(start, end, ev, task, now));

        var fits = plan.All(b => b.End <= now) && _dailyGoals.Any(g => !g.Done && OnMyDay(g) && g.DueTime == null) && DayPlanner.NextFree(_events, now, DayPlanner.DefaultMinutes) != null;
        if (plan.Count == 0) PlanList.Children.Add(PlanNote(over.Count > 1 ? "Nothing else planned today." : "Nothing blocked out yet."));
        if (fits)
        {
            var fit = new Button { Content = "Fit My Day in for me", Classes = { "quiet", "lead" }, HorizontalAlignment = HorizontalAlignment.Left };
            ToolTip.SetTip(fit, "An hour for each task, one after another around what's already planned");
            Avalonia.Automation.AutomationProperties.SetName(fit, "Fit My Day in");
            fit.Click += (_, _) => FitMyDayIn(DateTime.Today);
            PlanList.Children.Add(fit);
        }
    }

    private TextBlock PlanNote(string text) => new() { Text = text, FontSize = 12, Margin = new Thickness(9, 5, 8, 5), Foreground = Brush("MutedTextBrush") };

    // One stretch of the day. Clicking it opens it on the calendar.
    private Button PlanRow(DateTime start, DateTime end, CalendarEvent? ev, DailyGoal? task, DateTime now)
    {
        var current = ev != null && start <= now && end > now;
        var finished = task?.Done == true;

        var time = new TextBlock
        {
            Text = Clock(start), FontSize = 12, Width = 62, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0),
            FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal, Foreground = Brush(current ? "AccentBrush" : "MutedTextBrush")
        };
        DockPanel.SetDock(time, Dock.Left);
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 6, 9, 0), VerticalAlignment = VerticalAlignment.Top, Fill = HexBrush(ev?.Color) ?? Brush("HazardBrush") };
        DockPanel.SetDock(dot, Dock.Left);

        var title = ev?.Title ?? task!.Text;
        var under = current ? $"{ActivityCalendar.Duration((int)(end - now).TotalSeconds)} left" : ev != null ? ActivityCalendar.Duration((int)(end - start).TotalSeconds) : "Due";
        var words = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = title.Length == 0 ? "(No title)" : title, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal,
                    TextDecorations = finished ? TextDecorations.Strikethrough : null, Foreground = Brush(finished ? "MutedTextBrush" : "TextBrush")
                },
                new TextBlock { Text = under, FontSize = 11.5, Foreground = Brush(current ? "AccentBrush" : "MutedTextBrush") }
            }
        };

        var row = new Button { Content = new DockPanel { Children = { time, dot, words } }, Classes = { "ghost", "row" }, Opacity = finished || (ev != null && end <= now) ? 0.55 : 1 };
        ToolTip.SetTip(row, "Open it on the calendar");
        Avalonia.Automation.AutomationProperties.SetName(row, $"{Clock(start)} {title}");
        row.Click += (_, _) =>
        {
            ShowCalendar(start.Date, CalendarMode.Day);
            if (ev != null && _events.FirstOrDefault(x => x.Id == ev.Id) is { } fresh) OpenEventEditor(fresh.Clone(), false);
        };
        return row;
    }

    // An hour for each open task on My Day, from now (or 9 AM on a day ahead), around what's planned already.
    private void FitMyDayIn(DateTime day)
    {
        RefreshEvents();
        var from = day.Date == DateTime.Today ? DateTime.Now : day.Date.AddHours(9);
        var added = DayPlanner.FitIn(_dailyGoals.Where(g => !g.Done && OnMyDay(g)), _events, from, BlockColor, BlockMinutes);
        if (added.Count == 0)
        {
            ShowUndo("There's no room left in the day.", null);
            return;
        }
        AddBlocks(added, added.Count == 1 ? $"Blocked out {Clock(added[0].Start)}" : $"Blocked out {added.Count} tasks, {Clock(added[0].Start)} to {Clock(added[^1].End)}");
    }

    // A task's own hour: the next free one today.
    private void BlockOut(DailyGoal goal, DateTime day)
    {
        RefreshEvents();
        var from = day.Date == DateTime.Today ? DateTime.Now : day.Date.AddHours(9);
        if (DayPlanner.NextFree(_events, from, BlockMinutes(goal)) is not { } slot)
        {
            ShowUndo("There's no room left in the day.", null);
            return;
        }
        AddBlocks(new[] { DayPlanner.Block(goal, slot.Start, slot.End, BlockColor(goal)) }, $"Blocked out {Clock(slot.Start)} to {Clock(slot.End)}");
    }

    private void AddBlocks(IReadOnlyCollection<CalendarEvent> added, string what)
    {
        RefreshEvents();
        _events.AddRange(added);
        SaveEvents();
        ShowUndo(what, () =>
        {
            RefreshEvents();
            _events.RemoveAll(e => added.Any(a => a.Id == e.Id));
            SaveEvents();
        });
    }

    // Saves the calendar and brings whatever shows it up to date.
    private void SaveEvents()
    {
        _eventStore.Save(_events);
        RefreshCalendarPage();
        RefreshNextUp();
        RefreshPlan();
        RefreshTasksPopout();
    }

    // ---------- Sections that fold away ----------

    private void InitHomeFolds()
    {
        var saved = _settingsStore.Load().HomeFolds;
        foreach (var (name, section) in new[] { ("projects", FoldProjects), ("notes", FoldNotes), ("week", FoldWeek), ("quicklaunch", FoldQuickLaunch) })
        {
            section.IsExpanded = saved.TryGetValue(name, out var folded) && !folded;
            section.PropertyChanged += (_, e) =>
            {
                if (e.Property != Expander.IsExpandedProperty) return;
                var settings = _settingsStore.Load();
                settings.HomeFolds[name] = !section.IsExpanded;
                _settingsStore.Save(settings);
                if (!section.IsExpanded) return;
                if (section == FoldProjects) ShowBoard();
                if (section == FoldQuickLaunch) RefreshQuickLaunch();
                Dispatcher.UIThread.Post(() => section.BringIntoView(), DispatcherPriority.Loaded);
            };
        }
    }

    private void SummarizeNotes()
    {
        var first = (DailyNotesBox.Text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        FoldNotes.Tag = first == null ? "" : first.Length > 60 ? first[..60].TrimEnd() + "…" : first;
    }
}
