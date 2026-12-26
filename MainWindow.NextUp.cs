using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub;

// The top of Home: one thing to do now with a button that starts it (or the session that's running),
// the day's blocks from the calendar, and the sections below that fold away.
public partial class MainWindow
{
    private NextUp _next = new(NextUpKind.Nothing, "");

    // ---------- Next up ----------

    private void RefreshNextUp()
    {
        if (HomePanel.Visibility != Visibility.Visible) return;
        if (IsSessionActive)
        {
            ShowSessionCard();
            return;
        }

        var now = DateTime.Now;
        _next = NextUp.Pick(_dailyGoals, _events, _projects, now, LeadVideos());
        var something = _next.Kind != NextUpKind.Nothing;
        NextUpLabel.Text = _next.Kind switch { NextUpKind.Block => "Now", NextUpKind.Nothing => "Today", _ => "Next up" };
        NextUpWhy.Text = WhyNext(now);
        SetNextUpTitle(_next.Title);
        SetLine(NextUpDetail, _next.Kind == NextUpKind.Block ? _next.Project?.Name : _next.Detail);
        SetNextUpThen(_next.Then == null ? null : "Then  " + _next.Then, clock: false);

        // What the button does, before it's pressed: the timer it opens, in which mode, and what else it changes.
        var minutes = _next.Minutes(now);
        SetNextUpButton(something ? minutes is int m ? $"Start {DurationText.Format(m)}" : "Start" : _next.DayDone ? "Wrap up" : "Pick a task", something);
        SetLine(NextUpHow, !something ? null : string.Join(", ", new[]
        {
            ModeFor(_next.Task, _next.Project)?.Name,
            minutes != null ? "counts down" : "no time limit",
            _next.Task is { } task && !OnMyDay(task) ? "goes on My Day" : null
        }.OfType<string>()));
        NextUpDone.Visibility = _next.Task != null ? Visibility.Visible : Visibility.Collapsed;
        SetNextUpProgress(_next.Block is { } block ? (now - block.Start) / (block.End - block.Start) : null);
    }

    // Why it's this one.
    private string WhyNext(DateTime now)
    {
        if (_next.Block is { } block) return $"planned until {Clock(block.End)}";
        if (_next.Kind == NextUpKind.Project) return _next.Project is { IsMain: true } ? "the next step in a main project" : "the next step in what you worked on last";
        if (_next.Task is not { } task) return "";
        return _events.Any(e => e.TaskKey == task.StableKey && e.Start > now && e.Start.Date == now.Date) ? "first in today's plan" : task.Starred ? "starred on My Day" : "first on My Day";
    }

    private void ShowSessionCard()
    {
        NextUpLabel.Text = "Working on";
        NextUpWhy.Text = "";
        SetNextUpTitle(_activeTask?.Text ?? _activeProject?.Name ?? _activeMode?.Name ?? "Session");
        SetLine(NextUpDetail, _activeTask != null ? _activeProject?.Name ?? _activeMode?.Name : null);
        SetNextUpButton("Back to the timer", false);
        // One small line for what's coming; nothing else asks for attention while something's running.
        SetLine(NextUpHow, DayPlanner.Next(_events, DateTime.Now) is { } next && next.Start.Date == DateTime.Today ? $"{next.Title} at {Clock(next.Start)}" : null);
        NextUpDone.Visibility = _activeTask != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateNextUpClock();
    }

    // The running session's time on the card. Every second, so it only touches the time.
    private void UpdateNextUpClock()
    {
        if (!IsSessionActive) return;
        SetNextUpThen(_paused ? TimerDisplay.Text + "  ·  Paused" : TimerDisplay.Text, clock: true);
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
        Motion.Rise(NextUpTitle, 6, Motion.Medium);
    }

    // The card's last line: what comes after, small, or the running time, big enough to read across the room.
    private void SetNextUpThen(string? text, bool clock)
    {
        SetLine(NextUpThen, text);
        if (NextUpThen.FontSize == (clock ? 40 : 13.5)) return;
        NextUpThen.FontSize = clock ? 40 : 13.5;
        NextUpThen.Margin = new Thickness(0, clock ? 6 : 10, 0, 0);
        if (clock) Themed(NextUpThen, TextBlock.FontFamilyProperty, "NumberFont");
        else NextUpThen.ClearValue(TextBlock.FontFamilyProperty);
        Themed(NextUpThen, TextBlock.ForegroundProperty, clock ? "AccentBrush" : "MutedTextBrush");
    }

    private static void SetLine(TextBlock line, string? text)
    {
        if (line.Text != (text ?? "")) line.Text = text ?? "";
        line.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetNextUpButton(string label, bool play)
    {
        if (NextUpStart.Tag as string == label) return;
        NextUpStart.Tag = label;
        System.Windows.Automation.AutomationProperties.SetName(NextUpStart, label);
        if (!play)
        {
            NextUpStart.Content = label;
            return;
        }
        var glyph = new TextBlock { Text = "\uE768", FontSize = 14, Margin = new Thickness(0, 1, 10, 0) };
        var words = new TextBlock { Text = label, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Themed(glyph, StyleProperty, "IconGlyph");
        foreach (var part in new[] { glyph, words })
            part.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = NextUpStart });
        NextUpStart.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, words } };
    }

    private void SetNextUpProgress(double? fraction)
    {
        NextUpTrack.Visibility = fraction == null ? Visibility.Collapsed : Visibility.Visible;
        var to = Math.Clamp(fraction ?? 0, 0, 1);
        if (Math.Abs(NextUpFill.ScaleX - to) > 0.0005)
            Motion.Fill(NextUpFill, ScaleTransform.ScaleXProperty, to);
    }

    private async void NextUpStart_Click(object sender, RoutedEventArgs e)
    {
        if (IsSessionActive) ShowActiveSessionPanel();
        else if (_next.Kind != NextUpKind.Nothing) await StartOn(_next.Task, _next.Project, _next.Minutes(DateTime.Now));
        else if (_next.DayDone) WrapUpDay_Click(sender, e);
        else OpenSuggestions();
    }

    private void NextUpDone_Click(object sender, RoutedEventArgs e)
    {
        if (IsSessionActive) SessionTask_Done();
        else if (_next.Task is { } task) task.Done = true;
        UpdateDailyProgress();
    }

    // ---------- Today's plan ----------

    private void PlanDay_Click(object sender, RoutedEventArgs e) => ShowMorning(again: _today?.Planned == true);

    private void RefreshPlan()
    {
        if (HomePanel.Visibility != Visibility.Visible) return;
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

        var planned = _today?.Planned == true;
        if (plan.Count == 0) PlanList.Children.Add(PlanNote(over.Count > 1 ? "Nothing else planned today." : "Nothing planned yet."));
        // Something's time went by without it getting done, and it has no other today.
        var slipped = planned && _events.Any(e => e.Start.Date == today && e.End <= now && TaskOf(e) is { Done: false } && !_events.Any(x => x.TaskKey == e.TaskKey && x.End > now));
        PlanDayText.Text = planned ? "Change your plan" : "Plan your day";
        PlanDayHint.Text = planned ? "Add a task, or move things" : "Tasks, time, done";
        PlanDayButton.ToolTip = planned ? "The rest of today, laid out again from now" : "Say what has to get done, and each thing gets a time";
        System.Windows.Automation.AutomationProperties.SetName(PlanDayButton, planned ? "Replan the rest of today" : "Plan my day");
        if (slipped)
        {
            var behind = Quiet("Running behind? Lay out the rest again", "Lay out the rest of today again", () => ShowMorning(again: true), "AccentBrush");
            behind.HorizontalAlignment = HorizontalAlignment.Left;
            PlanList.Children.Add(behind);
        }
    }

    private static TextBlock PlanNote(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 13.5, Margin = new Thickness(9, 5, 8, 5) };
        Themed(note, TextBlock.ForegroundProperty, "MutedTextBrush");
        return note;
    }

    // One stretch of the day. Clicking it opens it on the calendar.
    private Button PlanRow(DateTime start, DateTime end, CalendarEvent? ev, DailyGoal? task, DateTime now)
    {
        var current = ev != null && start <= now && end > now;
        var finished = task?.Done == true;

        var time = new TextBlock { Text = Clock(start), FontSize = 13.5, Width = 62, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal };
        Themed(time, TextBlock.ForegroundProperty, current ? "AccentBrush" : "MutedTextBrush");
        DockPanel.SetDock(time, Dock.Left);
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 6, 9, 0), VerticalAlignment = VerticalAlignment.Top };
        if (HexBrush(ev?.Color) is { } color) dot.Fill = color;
        else Themed(dot, Shape.FillProperty, "HazardBrush");
        DockPanel.SetDock(dot, Dock.Left);

        var title = ev?.Title ?? task!.Text;
        var name = new TextBlock
        {
            Text = title.Length == 0 ? "(No title)" : title, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
            TextDecorations = finished ? TextDecorations.Strikethrough : null
        };
        Themed(name, TextBlock.ForegroundProperty, finished ? "MutedTextBrush" : "TextBrush");
        var words = new StackPanel { Children = { name } };
        var under = current ? $"{ActivityCalendar.Duration((int)(end - now).TotalSeconds)} left" : ev != null ? ActivityCalendar.Duration((int)(end - start).TotalSeconds) : "Due";
        var line = new TextBlock { Text = under, FontSize = 13 };
        Themed(line, TextBlock.ForegroundProperty, current ? "AccentBrush" : "MutedTextBrush");
        words.Children.Add(line);

        var row = new Button { Content = new DockPanel { Children = { time, dot, words } }, Opacity = finished || (ev != null && end <= now) ? 0.55 : 1, ToolTip = "Open it on the calendar" };
        Themed(row, StyleProperty, "RowButton");
        System.Windows.Automation.AutomationProperties.SetName(row, $"{Clock(start)} {title}");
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

    // The empty notepad says what it's for.
    private void ShowNotesHint() => DailyNotesHint.Visibility = DailyNotesBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
}
