using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using BijouHub.Mac.Controls;
using BijouHub.Mac.Views;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Mac;

// My Day: Home's list holds only what was picked for today (Services.MyDay has the rules). The rest
// of the tasks wait right under it, the ones that matter first, a click away from being on it. Same
// behavior as Windows.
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
        SyncVisibleGoals();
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
        if (on) Dispatcher.UIThread.Post(() => ShowArrival(goal), DispatcherPriority.Loaded);
    }

    // ---------- Small movements ----------

    private static Animation Appear(int milliseconds, double from = 0)
    {
        var start = new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d) } };
        var end = new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d) } };
        if (from != 0)
        {
            start.Setters.Add(new Setter(TranslateTransform.YProperty, from));
            end.Setters.Add(new Setter(TranslateTransform.YProperty, 0d));
        }
        return new Animation { Duration = TimeSpan.FromMilliseconds(milliseconds), Easing = new CubicEaseOut(), Children = { start, end } };
    }

    // The row that just joined the list slides in, so the eye finds it.
    private void ShowArrival(DailyGoal goal)
    {
        if (HomePanel.IsVisible && DailyGoalsList.ContainerFromItem(goal) is { } row) _ = Appear(220, from: 10).RunAsync(row);
    }

    // ---------- Pick from your tasks ----------

    // For the chosen list's tab, plus anything past due whichever list it's on: a deadline doesn't hide behind a tab.
    private bool SuggestionInScope(MyDay.Suggestion s) =>
        !GoogleMode || _goalScope == AllScope || s.Why == MyDay.Reason.Overdue || GoogleGoalsSync.GroupOf(s.Goal) == _goalScope;

    private bool SuggestionsOpen => _dayView == DayView.Today && (_suggestOpen ?? !_dailyGoals.Any(g => !g.Done && OnMyDay(g)));

    private void SuggestToggle_Click(object? sender, RoutedEventArgs e)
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
        Dispatcher.UIThread.Post(() => (SuggestPanel.IsVisible ? (Control)SuggestPanel : AddGoalBar).BringIntoView(), DispatcherPriority.Loaded);
    }

    private void RefreshSuggestions()
    {
        var all = _dayView == DayView.Today ? MyDay.Suggest(_dailyGoals, TodayKey) : new List<MyDay.Suggestion>();
        var open = all.Count > 0 && SuggestionsOpen;
        SuggestToggle.IsVisible = all.Count > 0;
        SuggestPanel.IsVisible = open;
        SuggestList.Children.Clear();
        if (all.Count == 0) return;

        var heading = new TextBlock { FontSize = 12, Foreground = Brush("MutedTextBrush") };
        heading.Inlines!.Add(new Run($"{(open ? "▾" : "▸")}  Pick from your tasks  {all.Count}"));
        if (all.Count(s => s.Why == MyDay.Reason.Overdue) is var late and > 0)
            heading.Inlines.Add(new Run($"   {late} overdue") { FontWeight = FontWeight.SemiBold, Foreground = Brush("DangerBrush") });
        SuggestToggle.Content = heading;
        if (!open) return;

        var inScope = all.Where(SuggestionInScope).ToList();
        foreach (var suggestion in inScope.Take(_suggestEvery ? int.MaxValue : SuggestionsShown))
            SuggestList.Children.Add(SuggestionRow(suggestion));
        if (inScope.Count == 0)
        {
            SuggestList.Children.Add(new TextBlock { Text = $"Nothing left in {GroupLabel(_goalScope)}.", FontSize = 12, Margin = new Thickness(8, 4, 0, 6), Foreground = Brush("MutedTextBrush") });
        }
        else if (!_suggestEvery && inScope.Count > SuggestionsShown)
        {
            var more = new Button { Content = $"{inScope.Count - SuggestionsShown} more", Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(26, 0, 0, 0) };
            Avalonia.Automation.AutomationProperties.SetName(more, "Show every task");
            more.Click += (_, _) => { _suggestEvery = true; RefreshSuggestions(); };
            SuggestList.Children.Add(more);
        }
    }

    private Button SuggestionRow(MyDay.Suggestion suggestion)
    {
        var goal = suggestion.Goal;
        var plus = new LineIcon { Kind = "add", Width = 14, Height = 14, Margin = new Thickness(0, 0, 12, 0), Foreground = Brush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(plus, Dock.Left);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = goal.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextBrush") });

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
            var line = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush("MutedTextBrush") };
            for (var i = 0; i < bits.Count; i++)
            {
                if (i > 0) line.Inlines!.Add(new Run("  ·  "));
                var run = new Run(bits[i]);
                if (i == 0 && suggestion.Why == MyDay.Reason.Overdue) run.Foreground = Brush("DangerBrush");
                line.Inlines!.Add(run);
            }
            words.Children.Add(line);
        }

        var row = new Button { Content = new DockPanel { Children = { plus, words } }, Classes = { "ghost", "row" } };
        ToolTip.SetTip(row, "Put it on My Day");
        Avalonia.Automation.AutomationProperties.SetName(row, "Add to My Day: " + goal.Text);
        row.Click += (_, _) =>
        {
            _suggestOpen = true; // there's often another one to pick
            SetMyDay(goal, true);
        };
        row.ContextRequested += (_, e) => OpenGoalMenu(row, goal, e);
        return row;
    }

    // ---------- Rows ----------

    private async void GoalStart_Click(object? sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is { } goal) await StartOn(goal, null, null);
    }

    // The ⋯ on a row: the same menu as a right click on it.
    private void GoalMore_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DailyGoal goal } button) OpenGoalMenu(button, goal, null);
    }

    private void GoalMyDay_Click(object? sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is { } goal) SetMyDay(goal, !OnMyDay(goal));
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

    // A session on a task, a video or both, with the video's own mode. A task with no video uses the
    // study mode if it's a Study task, else the mode last started from the timer widget, else the first.
    private async Task StartOn(DailyGoal? task, Project? project, int? minutes)
    {
        project ??= _projects.FirstOrDefault(p => p.Id == task?.ProjectId);
        if (IsSessionActive && task != null && _activeTask == task)
        {
            ShowSession(); // already on it
            return;
        }

        var mode = project != null
            ? _modes.FirstOrDefault(m => m.Id == project.LinkedModeId)
            : (task != null && GoogleGoalsSync.GroupOf(task) == "STUDY" ? _modes.FirstOrDefault(m => m.IsStudy) : null)
              ?? _modes.FirstOrDefault(m => m.Id == _settingsStore.Load().WidgetModeId) ?? _modes.FirstOrDefault();
        if (project == null && mode == null)
        {
            await PromptWindow.Notice(this, "Start", "Make a mode first: a session needs a project or a mode to be about.");
            return;
        }
        if (task != null && !OnMyDay(task)) SetMyDay(task, true);
        await BeginSession(mode, project, null, minutes, countDown: minutes != null, task: task);
    }

    // ---------- Undo ----------

    private Action? _undo;
    private Action? _undoGone;
    private DispatcherTimer? _undoTimer;

    // Says what was just done, with a few seconds to take it back (or just says it, with no `undo`).
    // `gone` runs once that chance has passed.
    private void ShowUndo(string what, Action? undo, Action? gone = null)
    {
        CloseUndo(final: true);
        _undo = undo;
        _undoGone = gone;
        UndoToastText.Text = what;
        UndoToastButton.IsVisible = undo != null;
        UndoToast.Padding = undo == null ? new Thickness(16, 11) : new Thickness(16, 6, 6, 6);
        UndoToast.IsVisible = true;
        _ = Appear(160).RunAsync(UndoToast);
        if (_undoTimer == null)
        {
            _undoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
            _undoTimer.Tick += (_, _) => CloseUndo(final: true);
        }
        _undoTimer.Start();
    }

    private void CloseUndo(bool final)
    {
        _undoTimer?.Stop();
        UndoToast.IsVisible = false;
        var gone = _undoGone;
        _undo = _undoGone = null;
        if (final) gone?.Invoke();
    }

    private void UndoToast_Click(object? sender, RoutedEventArgs e)
    {
        var undo = _undo;
        CloseUndo(final: false);
        undo?.Invoke();
    }

    // Deletes a task, on Google too once the chance to undo has passed.
    private void DeleteGoal(DailyGoal goal)
    {
        var index = _dailyGoals.IndexOf(goal);
        if (index < 0) return;
        goal.PropertyChanged -= DailyGoal_PropertyChanged;
        _googlePending++; // a refresh from Google would bring it straight back
        _dailyGoals.Remove(goal);
        SyncVisibleGoals();
        UpdateDailyProgress();
        ShowUndo($"Deleted “{goal.Text}”", undo: () =>
        {
            _googlePending--;
            goal.PropertyChanged += DailyGoal_PropertyChanged;
            _dailyGoals.Insert(Math.Min(index, _dailyGoals.Count), goal);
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
