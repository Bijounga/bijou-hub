using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub;

// My Day: Home's list holds only what was picked for today (Services.MyDay has the rules). The rest
// of the tasks wait right under it, the ones that matter first, a click away from being on it.
public partial class MainWindow
{
    private const int SuggestionsShown = 6;

    private bool? _suggestOpen;      // null (each time Home opens): open while nothing's picked, shut once something is
    private bool _suggestEvery;      // the whole list rather than its first few

    private bool OnMyDay(DailyGoal goal) => MyDay.Has(goal, TodayKey);

    // Several changes to tasks as one: one save, one redraw. For what stays in BijouHub (My Day does);
    // changes Google should hear about go through the properties as usual.
    private void ChangeTasks(Action change)
    {
        _relinking = true;
        try { change(); }
        finally { _relinking = false; }
        RefreshGoalViews();
        SaveDailyPlan();
        RefreshTasksPopout();
    }

    private void SetMyDay(DailyGoal goal, bool on)
    {
        ChangeTasks(() =>
        {
            if (on) MyDay.Add(goal, TodayKey);
            else MyDay.Remove(goal, TodayKey);
        });
    }


    // ---------- Pick from your tasks ----------

    // For the chosen list's tab, plus anything past due whichever list it's on: a deadline doesn't hide behind a tab.
    private bool SuggestionInScope(MyDay.Suggestion s) =>
        !GoogleMode || _goalScope == AllScope || s.Why == MyDay.Reason.Overdue || GoogleGoalsSync.GroupOf(s.Goal) == _goalScope;

    private bool SuggestionsOpen => _dayView == DayView.Today && (_suggestOpen ?? !_dailyGoals.Any(g => !g.Done && OnMyDay(g)));

    private void SuggestToggle_Click(object sender, RoutedEventArgs e)
    {
        _suggestOpen = !SuggestionsOpen;
        _suggestEvery = false;
        UpdateDailyProgress();
    }

    private void OpenSuggestions()
    {
        if (_dayView != DayView.Today) SetDayView(DayView.Today);
        _suggestOpen = true;
        UpdateDailyProgress();
        Dispatcher.BeginInvoke(() => (SuggestPanel.IsVisible ? (FrameworkElement)SuggestPanel : AddGoalBar).BringIntoView(), DispatcherPriority.Loaded);
    }

    private void RefreshSuggestions()
    {
        var all = _dayView == DayView.Today ? MyDay.Suggest(_dailyGoals, TodayKey) : new List<MyDay.Suggestion>();
        var open = all.Count > 0 && SuggestionsOpen;
        SuggestToggle.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SuggestPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SuggestList.Children.Clear();
        if (all.Count == 0) return;

        var heading = new TextBlock { FontSize = 13.5 };
        Themed(heading, TextBlock.ForegroundProperty, "MutedTextBrush");
        heading.Inlines.Add(new Run($"{(open ? "▾" : "▸")}  Pick from your tasks  {all.Count}"));
        if (all.Count(s => s.Why == MyDay.Reason.Overdue) is var late and > 0)
        {
            var warning = new Run($"   {late} overdue") { FontWeight = FontWeights.SemiBold };
            warning.SetResourceReference(TextElement.ForegroundProperty, "DangerBrush");
            heading.Inlines.Add(warning);
        }
        SuggestToggle.Content = heading;
        if (!open) return;

        var inScope = all.Where(SuggestionInScope).ToList();
        foreach (var suggestion in inScope.Take(_suggestEvery ? int.MaxValue : SuggestionsShown))
            SuggestList.Children.Add(SuggestionRow(suggestion));
        if (inScope.Count == 0)
        {
            var none = new TextBlock { Text = $"Nothing left in {GroupLabel(_goalScope)}.", FontSize = 13.5, Margin = new Thickness(8, 4, 0, 6) };
            Themed(none, TextBlock.ForegroundProperty, "MutedTextBrush");
            SuggestList.Children.Add(none);
        }
        else if (!_suggestEvery && inScope.Count > SuggestionsShown)
        {
            var more = new Button { Content = $"{inScope.Count - SuggestionsShown} more", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(26, 0, 0, 0) };
            Themed(more, StyleProperty, "QuietButton");
            System.Windows.Automation.AutomationProperties.SetName(more, "Show every task");
            more.Click += (_, _) => { _suggestEvery = true; RefreshSuggestions(); };
            SuggestList.Children.Add(more);
        }
    }

    private Button SuggestionRow(MyDay.Suggestion suggestion)
    {
        var goal = suggestion.Goal;
        var plus = new TextBlock { Text = "\uE710", FontSize = 14, Width = 28, HorizontalAlignment = HorizontalAlignment.Left };
        Themed(plus, StyleProperty, "IconGlyph");
        Themed(plus, TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(plus, Dock.Left);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = goal.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap };
        Themed(title, TextBlock.ForegroundProperty, "TextBrush");
        words.Children.Add(title);

        var (due, _) = DueText.Chip(goal, DateTime.MinValue, DateTime.Now);
        var why = suggestion.Why switch
        {
            MyDay.Reason.Overdue => $"Was due {due}",
            MyDay.Reason.Unfinished => goal.MyDay == DueText.Key(DateTime.Today.AddDays(-1)) ? "Left from yesterday" : "Left from " + DueText.DayLabel(DueText.Day(goal.MyDay) ?? DateTime.Today, DateTime.Today),
            MyDay.Reason.Starred => "★ Starred",
            _ => null
        };
        var bits = new[] { why, goal.ChipText, goal.PaceText }.Where(t => !string.IsNullOrEmpty(t)).ToList();
        if (bits.Count > 0)
        {
            var line = new TextBlock { FontSize = 13, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            Themed(line, TextBlock.ForegroundProperty, "MutedTextBrush");
            for (var i = 0; i < bits.Count; i++)
            {
                if (i > 0) line.Inlines.Add(new Run("  ·  "));
                var run = new Run(bits[i]);
                if (i == 0 && suggestion.Why == MyDay.Reason.Overdue) run.SetResourceReference(TextElement.ForegroundProperty, "DangerBrush");
                line.Inlines.Add(run);
            }
            words.Children.Add(line);
        }

        var row = new Button { Tag = goal, Content = new DockPanel { Children = { plus, words } }, ToolTip = "Put it on My Day", ContextMenu = new ContextMenu(), Focusable = true };
        Themed(row, StyleProperty, "RowButton");
        System.Windows.Automation.AutomationProperties.SetName(row, "Add to My Day: " + goal.Text);
        row.Click += (_, _) =>
        {
            _suggestOpen = true; // there's often another one to pick
            SetMyDay(goal, true);
        };
        row.ContextMenuOpening += (_, _) => BuildGoalMenu(row.ContextMenu, goal);
        return row;
    }

    // ---------- Rows ----------

    private async void GoalStart_Click(object sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is { } goal) await StartOn(goal, null, null);
    }

    // The ⋯ on a row: the same menu as a right click on it.
    private void GoalMore_Click(object sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is not { } goal || sender is not FrameworkElement button || VisualTreeHelperParentGrid(button) is not Grid { ContextMenu: { } menu }) return;
        BuildGoalMenu(menu, goal);
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void GoalMyDay_Click(object sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is { } goal) TurnMyDay(goal);
    }

    // On My Day or off it, by hand. Taken off, it says where the task still is.
    private void TurnMyDay(DailyGoal goal)
    {
        var on = !OnMyDay(goal);
        SetMyDay(goal, on);
        if (on) return;
        var where = goal.ProjectName is { Length: > 0 } project ? project : GoogleMode ? GroupLabel(GoogleGoalsSync.GroupOf(goal)) : "All tasks";
        ShowUndo($"{(goal.Due == TodayKey ? "Off My Day, still due today" : "Off My Day")}. It's in {where}.", () => SetMyDay(goal, true));
    }

    // The keyboard on a list of tasks: the arrows go from one to the next, Space ticks it, F2 edits it,
    // Delete deletes it (with Undo), and the menu key opens what else there is.
    private void AnswerKeys(ListBox list)
    {
        list.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is not CheckBox { DataContext: DailyGoal goal } box) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            void Go(int by)
            {
                var at = list.Items.IndexOf(goal) + by;
                if (at >= 0 && at < list.Items.Count && list.ItemContainerGenerator.ContainerFromIndex(at) is ListBoxItem row) Within<CheckBox>(row).FirstOrDefault()?.Focus();
            }
            switch (key)
            {
                case Key.Down: Go(1); break;
                case Key.Up: Go(-1); break;
                case Key.F2: goal.IsEditing = true; break;
                case Key.Delete: DeleteGoal(goal); break;
                case Key.Apps:
                case Key.F10 when Keyboard.Modifiers == ModifierKeys.Shift:
                    if (VisualTreeHelperParentGrid(box) is Grid { ContextMenu: { } menu })
                    {
                        BuildGoalMenu(menu, goal);
                        menu.PlacementTarget = box;
                        menu.IsOpen = true;
                    }
                    break;
                default: return;
            }
            e.Handled = true;
        };
    }

    // A ticked task stays a moment, struck through, before it goes to Completed.
    private void LetGo(DailyGoal goal)
    {
        goal.IsLeaving = goal.Done;
        if (!goal.Done) return;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        wait.Tick += (_, _) => { wait.Stop(); goal.IsLeaving = false; };
        wait.Start();
    }

    // ---------- Starting on something ----------

    // The mode a session on this would use: the video's own. A task with no video uses the study mode if
    // it's a Study task, else the mode last started from the timer widget, else the first.
    private WorkMode? ModeFor(DailyGoal? task, Project? project)
    {
        project ??= _projects.FirstOrDefault(p => p.Id == task?.ProjectId);
        if (project != null) return _modes.FirstOrDefault(m => m.Id == project.LinkedModeId);
        return (task != null && GoogleGoalsSync.GroupOf(task) == "STUDY" ? _modes.FirstOrDefault(m => m.IsStudy) : null)
            ?? _modes.FirstOrDefault(m => m.Id == _settingsStore.Load().WidgetModeId) ?? _modes.FirstOrDefault();
    }

    // A session on a task, a video or both.
    private async Task StartOn(DailyGoal? task, Project? project, int? minutes)
    {
        project ??= _projects.FirstOrDefault(p => p.Id == task?.ProjectId);
        if (IsSessionActive && task != null && _activeTask == task)
        {
            ShowActiveSessionPanel(); // already on it
            return;
        }

        var mode = ModeFor(task, project);
        if (project == null && mode == null)
        {
            MessageBox.Show("Make a mode first: a session needs a project or a mode to be about.", "Start", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (task != null && !OnMyDay(task)) SetMyDay(task, true);
        await BeginSession(mode, project, null, minutes, countDown: minutes != null, task: task);
    }

    // ---------- Undo ----------

    // One thing that was just done: its line at the bottom of the page, and what takes it back.
    private sealed class Toast
    {
        public required FrameworkElement Face;
        public Action? Undo, Gone;
        public required DispatcherTimer Left;
    }

    private readonly List<Toast> _toasts = new();

    // Says what was just done, with a few seconds to take it back (or just says it, with no `undo`).
    // Each has its own seconds, and waits while the pointer's on it. `gone` runs once its chance has passed.
    private void ShowUndo(string what, Action? undo, Action? gone = null)
    {
        foreach (var said in _toasts.Where(t => t.Undo == null).ToList()) Close(said, final: true); // only the latest of those
        var row = new DockPanel();
        var face = new Border { BorderThickness = new Thickness(1), Padding = undo == null ? new Thickness(18, 12, 18, 12) : new Thickness(18, 7, 8, 7), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = row };
        Themed(face, Border.BackgroundProperty, "PanelBrush");
        Themed(face, Border.BorderBrushProperty, "AccentBrush");
        Themed(face, Border.CornerRadiusProperty, "TileRadius");
        var toast = new Toast { Face = face, Undo = undo, Gone = gone, Left = new DispatcherTimer { Interval = TimeSpan.FromSeconds(undo == null ? 5 : 7) } };
        if (undo != null)
        {
            var back = Quiet("Undo", _toasts.Any(t => t.Undo != null) ? "Undo: " + what : "Undo", () => { Close(toast, final: false); undo(); }, "AccentBrush");
            back.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(back, Dock.Right);
            row.Children.Add(back);
        }
        var words = Words(what, 14.5);
        words.TextWrapping = undo == null ? TextWrapping.Wrap : TextWrapping.NoWrap;
        words.TextTrimming = TextTrimming.CharacterEllipsis;
        words.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(words);

        toast.Left.Tick += (_, _) => Close(toast, final: true);
        face.MouseEnter += (_, _) => toast.Left.Stop();
        face.MouseLeave += (_, _) => { if (_toasts.Contains(toast)) toast.Left.Start(); };
        _toasts.Add(toast);
        UndoToast.Children.Add(face);
        Motion.Rise(face, 14, Motion.Short);
        toast.Left.Start();
    }

    private void Close(Toast toast, bool final)
    {
        if (!_toasts.Remove(toast)) return;
        toast.Left.Stop();
        UndoToast.Children.Remove(toast.Face);
        if (final) toast.Gone?.Invoke();
    }

    private void CloseUndo(bool final)
    {
        foreach (var toast in _toasts.ToList()) Close(toast, final);
    }

    // Ctrl+Z outside a text box: the last thing that can still be taken back.
    private bool UndoLast()
    {
        if (_toasts.LastOrDefault(t => t.Undo != null) is not { } toast) return false;
        Close(toast, final: false);
        toast.Undo!();
        return true;
    }

    // Deletes a task, on Google too once the chance to undo has passed.
    private void DeleteGoal(DailyGoal goal)
    {
        var index = _dailyGoals.IndexOf(goal);
        if (index < 0) return;
        var above = index > 0 ? _dailyGoals[index - 1] : null;
        goal.PropertyChanged -= DailyGoal_PropertyChanged;
        _googlePending++; // a refresh from Google would bring it straight back
        _dailyGoals.Remove(goal);
        UpdateDailyProgress();
        ShowUndo($"Deleted “{goal.Text}”", undo: () =>
        {
            _googlePending--;
            goal.PropertyChanged += DailyGoal_PropertyChanged;
            // Under the task it was under: others can have come and gone since.
            var back = above != null && _dailyGoals.IndexOf(above) is var at and >= 0 ? at + 1 : index;
            _dailyGoals.Insert(Math.Min(back, _dailyGoals.Count), goal);
            PinStarredGoals();
            if (GoogleMode && goal.TaskId == null) QueueGoogleCreate(goal);
            UpdateDailyProgress();
        }, gone: () =>
        {
            _googlePending--;
            PushGoalDeleted(goal);
        });
    }

    // A task just got its id on Google (it was new, or moved to another list): what was filed under the
    // old one (its place in the list, its pace, its time on the calendar) follows it.
    private void RekeyTask(string oldKey, DailyGoal goal)
    {
        var key = goal.StableKey;
        if (key == oldKey) return;
        SaveTaskOrder();
        if (_paces.FirstOrDefault(p => p.Key == oldKey) is { } pace)
        {
            pace.Key = key;
            _paceStore.Save(_paces);
        }
        RefreshEvents();
        if (DayPlanner.Rekey(_events, oldKey, key)) _eventStore.Save(_events);
    }
}
