using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using BijouHub.Mac.Views;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Mac;

// The pop-out task list: the open tasks in a small always-on-top window, with a tab for My Day and one
// per section, and a switch to a calendar view (a day agenda with a week strip). Same behavior as Windows.
public partial class MainWindow
{
    private const string MyDayScope = "MY DAY";

    private TasksPopoutWindow? _tasksPopout;
    private string _popoutScope = AllScope;
    private bool _popoutCalendar;
    private DateTime _popoutDay = DateTime.Today;

    private void TasksPopoutToggle_Click(object? sender, RoutedEventArgs e) => ToggleTasksPopout();

    private void ToggleTasksPopout()
    {
        if (_tasksPopout != null)
        {
            _tasksPopout.Close();
            return;
        }

        _popoutScope = AllScope; // it opens on All
        var window = new TasksPopoutWindow { ShowActivated = !_openingAtStartup };
        BijouHub.Mac.Services.WidgetPlacement.Layer(window, () => _widgetsOnTop);
        window.Positioned = BijouHub.Mac.Services.WidgetPlacement.Attach(window, _settingsStore.Load().TaskWidget, true, () => Screens, place =>
        {
            var settings = _settingsStore.Load();
            settings.TaskWidget.X = place.X;
            settings.TaskWidget.Y = place.Y;
            settings.TaskWidget.Width = place.Width;
            settings.TaskWidget.Height = place.Height;
            _settingsStore.Save(settings);
        });
        window.AddRequested += text =>
        {
            LoadDailyPlan(); // past midnight, it belongs to the new day
            var group = !GoogleMode || _popoutScope is AllScope or MyDayScope ? EditingGroup : _popoutScope;
            AddDailyGoal(new DailyGoal { Text = text, Group = group, MyDay = _popoutScope == MyDayScope ? TodayKey : null });
            UpdateDailyProgress();
            RefreshTasksPopout();
        };
        window.OpenCalendarRequested += () =>
        {
            BringToFront();
            ShowCalendar(_popoutDay, CalendarMode.Day);
        };
        window.Closed += (_, _) =>
        {
            _tasksPopout = null;
            ToolTip.SetTip(TasksPopoutButton, "Pop out the task list");
        };

        _tasksPopout = window;
        _popoutDay = DateTime.Today;
        ToolTip.SetTip(TasksPopoutButton, "Close the pop-out task list");
        RefreshTasksPopout();
        window.Show();
    }

    private bool PopoutInScope(DailyGoal goal) =>
        _popoutScope == MyDayScope ? OnMyDay(goal) : !GoogleMode || _popoutScope == AllScope || GoogleGoalsSync.GroupOf(goal) == _popoutScope;

    private Button PopoutModeTab(string icon, string tooltip, string automationName, bool selected, Action click)
    {
        var button = new Button
        {
            Content = new BijouHub.Mac.Controls.LineIcon { Kind = icon, Width = 15, Height = 15, Foreground = Brush(selected ? "AccentBrush" : "MutedTextBrush") },
            Width = 36, Height = 26, Padding = new Thickness(0), CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Background = Brush(selected ? "CardHoverBrush" : "CardBrush"), BorderThickness = new Thickness(0)
        };
        ToolTip.SetTip(button, tooltip);
        Avalonia.Automation.AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => click();
        return button;
    }

    // Redraws the pop-out: header switch, tabs / day picker, and the task rows or the day agenda.
    private void RefreshTasksPopout()
    {
        if (_tasksPopout is not { } window) return;
        var groups = ScopeGroups();
        if (_popoutScope is not (AllScope or MyDayScope) && !groups.Contains(_popoutScope)) _popoutScope = EditingGroup;

        // Tasks / Calendar are a pair of icon tabs, so they read as a different thing from the pills below.
        var tabs = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        tabs.Children.Add(PopoutModeTab("tasks", "Tasks", "Popout tasks view", !_popoutCalendar, () => SetPopoutMode(false)));
        tabs.Children.Add(PopoutModeTab("calendar", "Calendar", "Popout calendar view", _popoutCalendar, () => SetPopoutMode(true)));
        window.HeaderPills.Children.Clear();
        window.HeaderPills.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = tabs,
            Background = Brush("CardBrush"), BorderBrush = Brush("BorderBrush")
        });
        window.ShowCalendarMode(_popoutCalendar);

        window.TopBar.Children.Clear();
        if (_popoutCalendar)
        {
            BuildPopoutCalendar(window);
            return;
        }

        BuildPopoutTabs(window, groups);
        window.TasksHost.Children.Clear();
        // Tasks with a pace sit at the top, whichever tab is open, so they don't get lost; the tabbed list is the rest.
        var paced = _dailyGoals.Where(g => !g.Done && !g.IsPlannedAfter(TodayKey) && g.HasPace).ToList();
        var rows = _dailyGoals.Where(g => !g.Done && (_popoutScope == MyDayScope || !g.IsPlannedAfter(TodayKey)) && !g.HasPace && PopoutInScope(g)).ToList();
        if (paced.Count > 0)
        {
            window.TasksHost.Children.Add(new TextBlock { Text = "PACE", FontSize = 10, Margin = new Thickness(0, 0, 0, 4), Foreground = Brush("MutedTextBrush") });
            foreach (var goal in paced) window.TasksHost.Children.Add(PopoutTaskRow(goal));
            window.TasksHost.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 8), Background = Brush("BorderBrush") });
        }
        foreach (var goal in rows) window.TasksHost.Children.Add(PopoutTaskRow(goal));
        window.SetEmpty(rows.Count + paced.Count == 0);
    }

    private Control PopoutTaskRow(DailyGoal goal)
    {
        var box = new CheckBox { IsChecked = false, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 8, 0) };
        Avalonia.Automation.AutomationProperties.SetName(box, goal.Text);
        box.Click += (_, _) => goal.Done = true; // it drops off the open list when the list is redrawn

        var text = new StackPanel { Children = { new TextBlock { Text = goal.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap } } };
        if (!string.IsNullOrEmpty(goal.DueChip))
            text.Children.Add(new TextBlock { Text = goal.DueChip, FontSize = 11, Foreground = Brush("MutedTextBrush") });

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 4) };
        Grid.SetColumn(text, 1);
        row.Children.Add(box);
        row.Children.Add(text);
        if (!string.IsNullOrEmpty(goal.ChipText))
        {
            var chip = new TextBlock { Text = goal.ChipText, FontSize = 11, MaxWidth = 90, Margin = new Thickness(8, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("AccentBrush") };
            Grid.SetColumn(chip, 2);
            row.Children.Add(chip);
        }
        if (goal.HasPace)
        {
            // A task with a pace: how far along today's (or this week's) share is.
            var ring = new BijouHub.Mac.Controls.PaceRing { Width = 20, Height = 20, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Fraction = goal.PaceFraction };
            ToolTip.SetTip(ring, goal.PaceText);
            Grid.SetColumn(ring, 3);
            row.Children.Add(ring);

            var start = new Button { Classes = { "ghost" }, Padding = new Thickness(5, 3), Margin = new Thickness(6, -2, 0, 0), VerticalAlignment = VerticalAlignment.Top, Content = new BijouHub.Mac.Controls.LineIcon { Kind = "play", Width = 12, Height = 12 } };
            ToolTip.SetTip(start, "Start working on it");
            Avalonia.Automation.AutomationProperties.SetName(start, "Start pace");
            start.Click += (_, _) =>
            {
                if (_paces.FirstOrDefault(p => p.Key == goal.StableKey) is { } pace) _ = StartPace(pace);
            };
            Grid.SetColumn(start, 4);
            row.Children.Add(start);
        }
        return row;
    }

    private void SetPopoutMode(bool calendar)
    {
        _popoutCalendar = calendar;
        if (calendar) _popoutDay = DateTime.Today;
        RefreshTasksPopout();
    }

    // All first, then My Day, then Editing / Life / Study / Other (with no Google connection there's just the one list).
    private void BuildPopoutTabs(TasksPopoutWindow window, IReadOnlyList<string> groups)
    {
        var tabs = new WrapPanel();
        foreach (var scope in (GoogleMode ? groups : Array.Empty<string>()).Prepend(MyDayScope).Prepend(AllScope))
        {
            var count = _dailyGoals.Count(g => !g.Done && (scope == MyDayScope ? OnMyDay(g) : !g.IsPlannedAfter(TodayKey) && (scope == AllScope || GoogleGoalsSync.GroupOf(g) == scope)));
            var s = scope;
            var name = scope == MyDayScope ? "My Day" : GroupLabel(scope);
            var pill = CalPill($"{name}  {count}", _popoutScope == scope, () =>
            {
                _popoutScope = s;
                RefreshTasksPopout();
            }, $"Popout {name} tab");
            pill.Margin = new Thickness(0, 0, 6, 6);
            tabs.Children.Add(pill);
        }
        window.TopBar.Children.Add(tabs);
    }

    // ‹ Thursday, Oct 8 › Today, a strip of the week, and that day's agenda below.
    private void BuildPopoutCalendar(TasksPopoutWindow window)
    {
        var next = CalPill("›", false, () => ShiftPopoutDay(1), "Popout next day");
        var today = CalPill("Today", false, () => { _popoutDay = DateTime.Today; RefreshTasksPopout(); }, "Popout today");
        var prev = CalPill("‹", false, () => ShiftPopoutDay(-1), "Popout previous day");
        prev.Margin = new Thickness(0);
        next.Margin = today.Margin = new Thickness(6, 0, 0, 0);
        var title = new TextBlock
        {
            Text = DayHeading(_popoutDay), FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
        };
        var nav = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(next, Dock.Right);
        DockPanel.SetDock(today, Dock.Right);
        DockPanel.SetDock(prev, Dock.Left);
        nav.Children.Add(next);
        nav.Children.Add(today);
        nav.Children.Add(prev);
        nav.Children.Add(title);
        window.TopBar.Children.Add(nav);

        // The week strip: a button per day, with a dot when something's on it.
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var weekStart = _popoutDay.Date.AddDays(-(((int)_popoutDay.DayOfWeek - (int)first + 7) % 7));
        RefreshEvents();
        var counts = CalendarEntries(weekStart, weekStart.AddDays(6)).GroupBy(e => e.Day).ToDictionary(g => g.Key, g => g.Count());
        var strip = new UniformGrid { Rows = 1 };
        for (var i = 0; i < 7; i++)
        {
            var day = weekStart.AddDays(i);
            var selected = day == _popoutDay.Date;
            var isToday = day == DateTime.Today;
            var abbreviation = day.ToString("ddd", CultureInfo.CurrentCulture);
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = abbreviation.Length > 3 ? abbreviation[..3] : abbreviation, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush(selected ? "AccentBrush" : "MutedTextBrush") },
                    new TextBlock { Text = day.Day.ToString(), FontSize = 14, FontWeight = isToday || selected ? FontWeight.SemiBold : FontWeight.Normal, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Brush(selected || isToday ? "AccentBrush" : "TextBrush") },
                    new Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 2, 0, 0), Fill = Brush("AccentBrush"), Opacity = counts.ContainsKey(day) ? 1 : 0 }
                }
            };
            var cell = new Border
            {
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(2, 4, 2, 3), Margin = new Thickness(1, 0), Child = stack,
                Background = Brush(selected ? "CardHoverBrush" : "CardBrush"), BorderBrush = Brush(selected ? "AccentBrush" : "SoftBorderBrush")
            };
            var button = new Button { Content = cell, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(button, $"Popout day {day.ToString("MMM d", CultureInfo.InvariantCulture)}");
            var d = day;
            button.Click += (_, _) => { _popoutDay = d; RefreshTasksPopout(); };
            strip.Children.Add(button);
        }
        window.TopBar.Children.Add(strip);

        // That day's agenda: events, timed tasks, finished tasks and tracked work.
        window.AgendaHost.Children.Clear();
        var dayEntries = CalendarEntries(_popoutDay.Date, _popoutDay.Date);
        if (dayEntries.Count == 0)
            window.AgendaHost.Children.Add(new TextBlock { Text = "Nothing on this day.", FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Foreground = Brush("MutedTextBrush") });
        foreach (var entry in dayEntries) window.AgendaHost.Children.Add(BuildEntryRow(entry, interactive: false));
    }

    private void ShiftPopoutDay(int days)
    {
        _popoutDay = _popoutDay.AddDays(days);
        RefreshTasksPopout();
    }
}
