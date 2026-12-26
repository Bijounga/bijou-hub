using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;
using BijouHub.Views;

namespace BijouHub;

// The Tasks page: every list at full size, like Microsoft To Do. Smart lists (My Day, Important,
// Planned, All) and each category's lists on the left (over the tasks on a narrow window); the chosen
// list's tasks on the right with its own add bar. It shows the same goals as Home, so a change in one
// is a change in both.
public partial class MainWindow
{
    private sealed record TaskView(string Key, string Title, Func<DailyGoal, bool> Includes, ListTarget? Target);

    private const double TasksSideBySideAt = 640; // wide enough for the lists beside the tasks

    private string _taskViewKey = "all";
    private TaskView? _taskView;
    private ListCollectionView? _tasksOpen;
    private ListCollectionView? _tasksDone;
    private bool _showCompleted;
    private bool _showEmptyLists;

    private void InitTasksPage()
    {
        // What was just done is said clear of the bar tasks are typed into.
        TasksPanel.IsVisibleChanged += (_, _) => UndoToast.Margin = new Thickness(0, 0, 0, TasksPanel.IsVisible ? 82 : 18);
        _tasksOpen = LiveView(g => !g.Done || g.IsLeaving);
        _tasksDone = LiveView(g => g.Done && !g.IsLeaving);
        TasksOpenList.ItemsSource = _tasksOpen;
        TasksDoneList.ItemsSource = _tasksDone;
        ListReorderBehavior.Enable(TasksOpenList, _dailyGoals);
        AnswerKeys(TasksOpenList);
        AnswerKeys(TasksDoneList);
        InitTaskDetails();
        // The lists' own (disabled) scrollers would swallow the wheel; the page scrolls instead.
        foreach (var list in new[] { TasksOpenList, TasksDoneList })
            list.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                TasksScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
            };
        TasksPanel.SizeChanged += (_, _) => FitTasks();
    }

    private void FitTasks()
    {
        var beside = TasksPanel.ActualWidth >= TasksSideBySideAt;
        TasksNavScroll.Visibility = beside ? Visibility.Visible : Visibility.Collapsed;
        TaskListsRow.Visibility = beside ? Visibility.Collapsed : Visibility.Visible;
        DrawTaskDetails();
    }

    // A view of the goals that re-filters itself as goals are ticked, starred, dated or moved.
    private ListCollectionView LiveView(Func<DailyGoal, bool> state)
    {
        var view = new ListCollectionView(_dailyGoals)
        {
            Filter = item => item is DailyGoal goal && state(goal) && (_taskView?.Includes(goal) ?? false),
            IsLiveFiltering = true
        };
        foreach (var property in new[] { nameof(DailyGoal.Done), nameof(DailyGoal.Starred), nameof(DailyGoal.Due), nameof(DailyGoal.Group), nameof(DailyGoal.ProjectName),
                     nameof(DailyGoal.IsLeaving), nameof(DailyGoal.MyDay), nameof(DailyGoal.NotMyDay) })
            view.LiveFilteringProperties.Add(property);
        return view;
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => ShowHome();

    private void NavTasks_Click(object sender, RoutedEventArgs e) => ShowTasks();

    // Pulls the latest from Google Tasks now, rather than waiting for the next automatic check.
    private async void TasksRefresh_Click(object sender, RoutedEventArgs e)
    {
        TasksRefreshButton.IsEnabled = false;
        TasksRefreshButton.Opacity = 0.5;
        try
        {
            LoadDailyPlan();
            RefreshTasksPage();
            await RefreshGoogleGoalsAsync();
            RefreshTasksPage();
        }
        finally
        {
            TasksRefreshButton.Opacity = 1;
            TasksRefreshButton.IsEnabled = true;
        }
    }

    private void ShowTasks()
    {
        HideAllPanels();
        ClearSidebarSelection();
        TasksPanel.Visibility = Visibility.Visible;
        Motion.RiseAll(TasksPanel.Children.OfType<FrameworkElement>());
        _detailProject = null;
        UpdateNotesPanelVisibility();
        SetNavHighlight();

        LoadDailyPlan();
        RefreshTasksPage();
        _ = RefreshGoogleGoalsAsync();
        Dispatcher.BeginInvoke(() => TasksInput.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    // The highlight on the left slides to the page that's showing, or goes when it's none of them.
    private void SetNavHighlight() => Dispatcher.BeginInvoke(() =>
    {
        var on = HomePanel.IsVisible || MorningPanel.IsVisible ? NavHomeButton : TasksPanel.IsVisible ? NavTasksButton : CalendarPanel.IsVisible ? NavCalendarButton : null;
        if (on == null) NavPill.Visibility = Visibility.Collapsed;
        else Motion.MoveTo(NavPill, on, NavRows, across: false);
    }, System.Windows.Threading.DispatcherPriority.Loaded);

    // The lists on the left: the smart ones, then each category (Editing, Study, Life, ...).
    private IEnumerable<TaskView> TaskViews()
    {
        yield return new TaskView("today", "My Day", g => g.Done || OnMyDay(g), null);
        yield return new TaskView("important", "Important", g => g.Starred, null);
        yield return new TaskView("planned", "Planned", g => g.Due != null, null);
        yield return new TaskView("all", "All tasks", _ => true, null);
        foreach (var group in ScopeGroups())
            foreach (var target in TargetsFor(group))
                yield return new TaskView("list:" + target.Key, target.Name ?? "General", g => IsTargetOf(target, g), target);
    }

    private static string GlyphFor(string key) => key switch
    {
        "today" => "",
        "important" => "",
        "planned" => "",
        "all" => "",
        _ => ""
    };

    private void RefreshTasksPage()
    {
        NavTasksCount.Text = _dailyGoals.Count(g => !g.Done) is var open and > 0 ? open.ToString() : "";
        if (TasksPanel.Visibility != Visibility.Visible) return;

        var views = TaskViews().ToList();
        _taskView = views.FirstOrDefault(v => v.Key == _taskViewKey) ?? views[0];
        _taskViewKey = _taskView.Key;
        BuildTaskListsNav(views);
        BuildTaskListsRow(views);

        _tasksOpen?.Refresh();
        _tasksDone?.Refresh();
        var openCount = _tasksOpen?.Count ?? 0;
        var doneCount = _tasksDone?.Count ?? 0;
        TasksTitle.Text = _taskView.Target is { Group: var group } && group != EditingGroup && GoogleMode
            ? $"{GroupLabel(group)} · {_taskView.Title}"
            : _taskView.Title;
        TasksCountText.Text = openCount == 0 ? "" : $"{openCount} open";
        TasksListMenuButton.Visibility = GoogleMode && _taskView.Target != null ? Visibility.Visible : Visibility.Collapsed;
        TasksEmptyText.Visibility = openCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        TasksEmptyText.Text = _taskView.Key == "today" && _dailyGoals.Any(g => !g.Done)
            ? "Nothing picked for today. In All tasks, click the sun on the ones you want."
            : "Nothing here. Add a task below.";
        TasksCompletedToggle.Visibility = doneCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        TasksCompletedText.Text = $"{(_showCompleted ? "▾" : "▸")}  Completed today  {doneCount}";
        TasksDoneList.Visibility = _showCompleted && doneCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        TasksInputPlaceholder.Text = _taskView.Key switch
        {
            "today" => "Add a task to My Day",
            "important" => "Add an important task",
            "planned" => "Add a task for today",
            _ when _taskView.Target != null => $"Add a task to {_taskView.Title}",
            _ => "Add a task"
        };
        DrawTaskDetails();
    }

    private void BuildTaskListsNav(List<TaskView> views)
    {
        TaskListsNav.Children.Clear();
        // Every video has a list, and most of them have nothing in them: those wait behind one line.
        var empty = views.Where(v => v.Target != null && v.Key != _taskViewKey && !_dailyGoals.Any(g => !g.Done && v.Includes(g))).ToList();
        string? lastGroup = "";
        foreach (var view in _showEmptyLists ? views : views.Except(empty))
        {
            var group = view.Target?.Group;
            if (view.Target != null && group != lastGroup)
            {
                var header = new TextBlock
                {
                    Text = GoogleMode ? GroupLabel(group!) : "Projects",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(12, 18, 0, 5)
                };
                header.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                TaskListsNav.Children.Add(header);
                lastGroup = group;
            }
            TaskListsNav.Children.Add(BuildTaskListRow(view));
        }
        if (empty.Count == 0) return;
        var toggle = new Button
        {
            Content = _showEmptyLists ? "Hide empty lists" : empty.Count == 1 ? "1 empty list" : $"{empty.Count} empty lists",
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 12, 0, 0), Focusable = false
        };
        Themed(toggle, StyleProperty, "QuietButton");
        System.Windows.Automation.AutomationProperties.SetName(toggle, _showEmptyLists ? "Hide empty lists" : "Show empty lists");
        toggle.Click += (_, _) =>
        {
            _showEmptyLists = !_showEmptyLists;
            RefreshTasksPage();
        };
        TaskListsNav.Children.Add(toggle);
    }

    // The same lists on a narrow window: the smart ones as pills, the rest behind one that opens them all.
    private void BuildTaskListsRow(List<TaskView> views)
    {
        TaskListsRow.Children.Clear();
        int Open(TaskView view) => _dailyGoals.Count(g => !g.Done && view.Includes(g));
        void Pick(TaskView view)
        {
            _taskViewKey = view.Key;
            RefreshTasksPage();
            TasksInput.Focus();
        }

        foreach (var view in views.Where(v => v.Target == null))
        {
            var label = Open(view) is var count and > 0 ? $"{view.Title}  {count}" : view.Title;
            TaskListsRow.Children.Add(CalPill(label, view.Key == _taskViewKey, () => Pick(view), $"{view.Title} tasks"));
        }
        if (views.All(v => v.Target == null)) return;

        var picked = views.FirstOrDefault(v => v.Target != null && v.Key == _taskViewKey);
        var lists = CalPill($"{picked?.Title ?? "Lists"}  ▾", picked != null, () => { }, "Lists");
        lists.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = lists, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var group in views.Where(v => v.Target != null).GroupBy(v => v.Target!.Group))
            {
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                foreach (var view in group)
                {
                    var name = GoogleMode && group.Key != EditingGroup ? $"{GroupLabel(group.Key)} · {view.Title}" : view.Title;
                    var item = new MenuItem { Header = Open(view) is var count and > 0 ? $"{name}  ({count})" : name, IsChecked = view.Key == _taskViewKey };
                    item.Click += (_, _) => Pick(view);
                    menu.Items.Add(item);
                }
            }
            menu.IsOpen = true;
        };
        TaskListsRow.Children.Add(lists);
    }

    private Button BuildTaskListRow(TaskView view)
    {
        var selected = view.Key == _taskViewKey;
        var count = _dailyGoals.Count(g => !g.Done && view.Includes(g));

        var glyph = new TextBlock { Text = GlyphFor(view.Key), FontSize = 16, Margin = new Thickness(0, 0, 12, 0) };
        glyph.SetResourceReference(StyleProperty, "IconGlyph");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, selected ? "AccentBrush" : "MutedTextBrush");
        var name = new TextBlock { Text = view.Title, FontSize = 14.5, TextTrimming = TextTrimming.CharacterEllipsis };
        if (selected) name.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var number = new TextBlock { Text = count > 0 ? count.ToString() : "", FontSize = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        DockPanel.SetDock(number, Dock.Right);
        DockPanel.SetDock(glyph, Dock.Left);

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new DockPanel { Children = { glyph, number, name } }
        };
        void Paint(bool lit)
        {
            if (lit) row.SetResourceReference(Border.BackgroundProperty, selected ? "PickedBrush" : "CardHoverBrush");
            else row.Background = System.Windows.Media.Brushes.Transparent;
        }
        Paint(selected);
        row.MouseEnter += (_, _) => Paint(true);
        row.MouseLeave += (_, _) => Paint(selected);

        var button = new Button
        {
            Content = row,
            Cursor = Cursors.Hand,
            Focusable = false,
            Margin = new Thickness(0, 0, 0, 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{view.Title} list");
        if (GoogleMode && view.Target is { } target) button.ContextMenu = ListMenu(target);
        button.Click += (_, _) =>
        {
            _taskViewKey = view.Key;
            RefreshTasksPage();
            TasksInput.Focus();
        };
        return button;
    }

    // ---------- Deleting a list ----------

    // What a list's ⋯ (and right-click) offers.
    private ContextMenu ListMenu(ListTarget target)
    {
        var menu = new ContextMenu();
        var delete = new MenuItem { Header = "Delete list…" };
        delete.Click += async (_, _) => await DeleteGoogleListAsync(target, askFirst: true);
        menu.Items.Add(delete);
        return menu;
    }

    private void TasksListMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_taskView?.Target is not { } target) return;
        var menu = ListMenu(target);
        menu.PlacementTarget = TasksListMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static string ListLabel(ListTarget target) => $"{GroupLabel(target.Group)} · {target.Name ?? GoogleGoalsSync.GeneralList}";

    // Deletes the list on Google (its tasks go with it, everywhere) and drops its tasks here.
    private async Task<bool> DeleteGoogleListAsync(ListTarget target, bool askFirst)
    {
        if (!GoogleMode || _googleSync == null) return false;
        var goals = _dailyGoals.Where(g => IsTargetOf(target, g)).ToList();
        if (askFirst)
        {
            var open = goals.Count(g => !g.Done);
            var what = open switch
            {
                0 => "Everything in it is deleted too",
                1 => "Its 1 open task is deleted too",
                _ => $"Its {open} open tasks are deleted too"
            };
            var sure = ChoiceWindow.Ask(this, "Delete list",
                $"Delete the list \"{ListLabel(target)}\" from Google Tasks?\n\n{what}, on your phone and everywhere else. This can't be undone.",
                "Delete list");
            if (sure != 0) return false;
        }

        await _googleLock.WaitAsync();
        try
        {
            await _googleSync.DeleteListAsync(target.Group, target.Name);
            SetSyncState(SyncState.Synced);
        }
        catch (Exception ex)
        {
            ReportGoogleError(ex);
            return false;
        }
        finally
        {
            _googleLock.Release();
        }

        // Gone on Google with the list; no per-task deletes to send.
        foreach (var goal in goals)
        {
            goal.PropertyChanged -= DailyGoal_PropertyChanged;
            _dailyGoals.Remove(goal);
        }
        if (_taskViewKey == "list:" + target.Key) _taskViewKey = "all";
        RefreshGoalScope();
        RefreshDailyProjectCombo();
        SaveDailyPlan();
        UpdateDailyProgress();
        return true;
    }

    private void TasksCompletedToggle_Click(object sender, RoutedEventArgs e) => ToggleShowCompleted();

    // One switch for the Completed section on Home and on the Tasks page; remembered.
    private void ToggleShowCompleted()
    {
        _showCompleted = !_showCompleted;
        var settings = _settingsStore.Load();
        settings.ShowCompletedGoals = _showCompleted;
        _settingsStore.Save(settings);
        UpdateCompletedSection();
        RefreshTasksPage();
    }

    // ---------- Adding to the open list ----------

    private void TasksAddBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInside<Button>(source)) return;
        TasksInput.Focus();
        e.Handled = true;
    }

    private void TasksInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        TasksInputPlaceholder.Visibility = TasksInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TasksInput.Text.IndexOfAny(new[] { '\n', '\r' }) < 0) return;
        var lines = TasksInput.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        TasksInput.Clear();
        AddToTaskView(lines.Select(l => l.TrimStart('-', '*', '•', ' ')));
    }

    private void TasksInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            TasksInput.Clear();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        var text = TasksInput.Text.Trim();
        if (text.Length == 0) return;
        TasksInput.Clear();
        AddToTaskView(new[] { text });
    }

    private void AddToTaskView(IEnumerable<string> texts)
    {
        LoadDailyPlan(); // past midnight, it belongs to the new day
        var target = _taskView?.Target;
        foreach (var text in texts.Where(t => t.Length > 0))
        {
            var goal = new DailyGoal
            {
                Text = text,
                Group = target?.Group ?? EditingGroup,
                ProjectId = target?.ProjectId,
                ProjectName = target?.Name,
                Starred = _taskViewKey == "important",
                Due = _pendingDue is DateTime d ? Services.DueText.Key(d) : _taskViewKey == "planned" ? TodayKey : null,
                DueTime = _pendingTime?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            };
            if (_taskViewKey == "today" && !goal.IsPlannedAfter(TodayKey)) goal.MyDay = TodayKey;
            AddDailyGoal(goal);
        }
        ClearPendingDue();
        UpdateDailyProgress();
    }

    private void TasksDue_Click(object sender, RoutedEventArgs e) => OpenDuePicker(TasksDueButton, null);
}
