using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;
using BijouHub.Views;

namespace BijouHub;

// The pop-out task list: the open tasks in a small always-on-top window, with a tab for My Day and one
// per section, and a switch to a calendar view (a day agenda with a week strip).
public partial class MainWindow
{
    private const string MyDayScope = "MY DAY";

    private TasksPopoutWindow? _tasksPopout;
    private ListCollectionView? _popoutView;
    private ListCollectionView? _popoutPacedView;
    private string _popoutScope = AllScope;
    private bool _popoutCalendar;
    private DateTime _popoutDay = DateTime.Today;

    private void TasksPopoutToggle_Click(object sender, RoutedEventArgs e) => ToggleTasksPopout();

    private void ToggleTasksPopout()
    {
        if (_tasksPopout != null)
        {
            _tasksPopout.Close();
            return;
        }

        _popoutScope = AllScope; // it opens on All
        var window = new TasksPopoutWindow { ShowActivated = !_openingAtStartup };
        WidgetPlacement.Layer(window, () => _widgetsOnTop);
        WidgetPlacement.Attach(window, _settingsStore.Load().TaskWidget, true, place =>
        {
            var settings = _settingsStore.Load();
            settings.TaskWidget.X = place.X;
            settings.TaskWidget.Y = place.Y;
            settings.TaskWidget.Width = place.Width;
            settings.TaskWidget.Height = place.Height;
            _settingsStore.Save(settings);
        });
        WidgetLook.TextSize(window, window.SmallerButton, window.BiggerButton, _settingsStore.Load().TaskWidget.TextSize, window.SetTextSize, size =>
        {
            var settings = _settingsStore.Load();
            settings.TaskWidget.TextSize = size;
            _settingsStore.Save(settings);
        });
        // Tasks with a pace sit in their own list at the top, whichever tab is open; the tabbed list is the rest.
        _popoutView = new ListCollectionView(_dailyGoals)
        {
            Filter = item => item is DailyGoal g && !g.Done && !g.IsPlannedAfter(TodayKey) && !g.HasPace && PopoutInScope(g),
            IsLiveFiltering = true
        };
        _popoutPacedView = new ListCollectionView(_dailyGoals)
        {
            Filter = item => item is DailyGoal g && !g.Done && !g.IsPlannedAfter(TodayKey) && g.HasPace,
            IsLiveFiltering = true
        };
        foreach (var property in new[] { nameof(DailyGoal.Done), nameof(DailyGoal.Group), nameof(DailyGoal.ProjectName), nameof(DailyGoal.Due), nameof(DailyGoal.HasPace), nameof(DailyGoal.MyDay), nameof(DailyGoal.NotMyDay) })
        {
            _popoutView.LiveFilteringProperties.Add(property);
            _popoutPacedView.LiveFilteringProperties.Add(property);
        }
        window.TasksList.ItemsSource = _popoutView;
        window.PacedList.ItemsSource = _popoutPacedView;
        window.StartPaceRequested += goal =>
        {
            if (_paces.FirstOrDefault(p => p.Key == goal.StableKey) is { } pace) _ = StartPace(pace);
        };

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
            _popoutView = null;
            _popoutPacedView = null;
            SetIconButton(TasksPopoutButton, "", "Pop out the task list");
        };

        _tasksPopout = window;
        _popoutDay = DateTime.Today;
        SetIconButton(TasksPopoutButton, "", "Close the pop-out task list");
        RefreshTasksPopout();
        window.Show();
    }

    private bool PopoutInScope(DailyGoal goal) =>
        _popoutScope == MyDayScope ? OnMyDay(goal) : !GoogleMode || _popoutScope == AllScope || GoogleGoalsSync.GroupOf(goal) == _popoutScope;

    private Button PopoutModeTab(string glyph, string tooltip, string automationName, bool selected, Action click)
    {
        var icon = new TextBlock
        {
            Style = (Style)FindResource("IconGlyph"), Text = glyph, FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        Themed(icon, TextBlock.ForegroundProperty, selected ? "AccentBrush" : "MutedTextBrush");
        var tab = new Border { Width = 36, Height = 26, CornerRadius = new CornerRadius(6), Child = icon };
        Themed(tab, Border.BackgroundProperty, selected ? "CardHoverBrush" : "CardBrush");
        var button = new Button
        {
            Content = tab, Cursor = System.Windows.Input.Cursors.Hand, Focusable = false, ToolTip = tooltip,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
        };
        System.Windows.Automation.AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => click();
        return button;
    }

    // Redraws the pop-out's tabs / day picker and its calendar agenda. The task list itself follows
    // the goals live; this keeps the counts on the tabs right.
    private void RefreshTasksPopout()
    {
        if (_tasksPopout is not { } window) return;
        var groups = ScopeGroups();
        if (_popoutScope is not (AllScope or MyDayScope) && !groups.Contains(_popoutScope)) _popoutScope = EditingGroup;

        // Tasks / Calendar are a pair of icon tabs, so they read as a different thing from the pills below.
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(PopoutModeTab("\uE73A", "Tasks", "Popout tasks view", !_popoutCalendar, () => SetPopoutMode(false)));
        tabs.Children.Add(PopoutModeTab("\uE787", "Calendar", "Popout calendar view", _popoutCalendar, () => SetPopoutMode(true)));
        var switcher = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = tabs };
        Themed(switcher, Border.BackgroundProperty, "CardBrush");
        Themed(switcher, Border.BorderBrushProperty, "BorderBrush");
        window.HeaderPills.Children.Clear();
        window.HeaderPills.Children.Add(switcher);
        window.ShowCalendarMode(_popoutCalendar);

        window.TopBar.Children.Clear();
        if (_popoutCalendar) BuildPopoutCalendar(window);
        else BuildPopoutTabs(window, groups);
        _popoutView?.Refresh();
        _popoutPacedView?.Refresh();
        window.SetEmpty(!_popoutCalendar && (_popoutView?.Count ?? 0) + (_popoutPacedView?.Count ?? 0) == 0);
        window.PacedSection.Visibility = (_popoutPacedView?.Count ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        var nav = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var next = CalPill("›", false, () => ShiftPopoutDay(1), "Popout next day");
        DockPanel.SetDock(next, Dock.Right);
        var today = CalPill("Today", false, () => { _popoutDay = DateTime.Today; RefreshTasksPopout(); }, "Popout today");
        DockPanel.SetDock(today, Dock.Right);
        var prev = CalPill("‹", false, () => ShiftPopoutDay(-1), "Popout previous day");
        prev.Margin = new Thickness(0);
        DockPanel.SetDock(prev, Dock.Left);
        var title = new TextBlock { Text = DayHeading(_popoutDay), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Themed(title, TextBlock.ForegroundProperty, "TextBrush");
        nav.Children.Add(next);
        nav.Children.Add(today);
        nav.Children.Add(prev);
        nav.Children.Add(title);
        window.TopBar.Children.Add(nav);

        // The week strip: a button per day, with a dot when something's on it.
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var weekStart = _popoutDay.Date.AddDays(-(((int)_popoutDay.DayOfWeek - (int)first + 7) % 7));
        RefreshEvents();
        var entries = CalendarEntries(weekStart, weekStart.AddDays(6)).GroupBy(e => e.Day).ToDictionary(g => g.Key, g => g.Count());
        var strip = new UniformGrid { Rows = 1 };
        for (var i = 0; i < 7; i++)
        {
            var day = weekStart.AddDays(i);
            var selected = day == _popoutDay.Date;
            var isToday = day == DateTime.Today;
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var name = new TextBlock { Text = day.ToString("ddd", CultureInfo.CurrentCulture).Substring(0, Math.Min(3, day.ToString("ddd", CultureInfo.CurrentCulture).Length)), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            Themed(name, TextBlock.ForegroundProperty, selected ? "AccentBrush" : "MutedTextBrush");
            var number = new TextBlock { Text = day.Day.ToString(), FontSize = 14, FontWeight = isToday || selected ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
            Themed(number, TextBlock.ForegroundProperty, selected || isToday ? "AccentBrush" : "TextBrush");
            var dot = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 2, 0, 0), Opacity = entries.ContainsKey(day) ? 1 : 0 };
            Themed(dot, System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            stack.Children.Add(name);
            stack.Children.Add(number);
            stack.Children.Add(dot);
            var cell = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(2, 4, 2, 3), Margin = new Thickness(1, 0, 1, 0), Child = stack };
            Themed(cell, Border.BackgroundProperty, selected ? "CardHoverBrush" : "CardBrush");
            Themed(cell, Border.BorderBrushProperty, selected ? "AccentBrush" : "SoftBorderBrush");
            var button = new Button
            {
                Content = cell, Cursor = System.Windows.Input.Cursors.Hand, Focusable = false,
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Popout day {day.ToString("MMM d", CultureInfo.InvariantCulture)}");
            var d = day;
            button.Click += (_, _) => { _popoutDay = d; RefreshTasksPopout(); };
            strip.Children.Add(button);
        }
        window.TopBar.Children.Add(strip);

        // That day's agenda: events, timed tasks, finished tasks and tracked work.
        window.AgendaHost.Children.Clear();
        var dayEntries = CalendarEntries(_popoutDay.Date, _popoutDay.Date);
        if (dayEntries.Count == 0)
        {
            var none = new TextBlock { Text = "Nothing on this day.", FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
            Themed(none, TextBlock.ForegroundProperty, "MutedTextBrush");
            window.AgendaHost.Children.Add(none);
        }
        foreach (var entry in dayEntries) window.AgendaHost.Children.Add(BuildEntryRow(entry, interactive: false));
    }

    private void ShiftPopoutDay(int days)
    {
        _popoutDay = _popoutDay.AddDays(days);
        RefreshTasksPopout();
    }
}
