using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Views;

namespace BijouHub;

// Planning tomorrow, the daily target ring and Quick Capture.
public partial class MainWindow
{
    // ---------- Plan tomorrow ----------

    // The goal list shows My Day (what's picked for today, and what got finished), tomorrow's plan, or
    // everything dated after tomorrow.
    private enum DayView { Today, Tomorrow, Upcoming }

    private DayView _dayView = DayView.Today;

    private static string TodayKey => DailyPlanStore.Key(DateTime.Today);
    private static string TomorrowKey => DailyPlanStore.Key(DateTime.Today.AddDays(1));

    private bool InDay(DailyGoal goal) => _dayView switch
    {
        DayView.Tomorrow => goal.Due == TomorrowKey,
        DayView.Upcoming => goal.IsPlannedAfter(TomorrowKey),
        _ => goal.Done || OnMyDay(goal)
    };

    // A goal added while looking at Tomorrow or Upcoming lands on that day.
    private string? DayViewDefault() => _dayView switch
    {
        DayView.Tomorrow => TomorrowKey,
        DayView.Upcoming => DailyPlanStore.Key(DateTime.Today.AddDays(2)),
        _ => null
    };

    private void DayToday_Click(object sender, RoutedEventArgs e) => SetDayView(DayView.Today);
    private void DayTomorrow_Click(object sender, RoutedEventArgs e) => SetDayView(DayView.Tomorrow);
    private void DayUpcoming_Click(object sender, RoutedEventArgs e) => SetDayView(DayView.Upcoming);

    private void SetDayView(DayView view)
    {
        _dayView = view;
        RefreshGoalScope();
        UpdateDailyProgress();
        DailyGoalInput.Focus();
    }

    private void RefreshDayTabs()
    {
        foreach (var (tab, view) in new[] { (DayTodayText, DayView.Today), (DayTomorrowText, DayView.Tomorrow), (DayUpcomingText, DayView.Upcoming) })
        {
            tab.SetResourceReference(ForegroundProperty, view == _dayView ? "TextBrush" : "MutedTextBrush");
            tab.FontWeight = view == _dayView ? FontWeights.SemiBold : FontWeights.Normal;
            tab.FontSize = 14;
        }
        MoveDayPill();

        var planned = _dailyGoals.Count(g => g.Due == TomorrowKey && !g.Done);
        var later = _dailyGoals.Count(g => g.IsPlannedAfter(TomorrowKey) && !g.Done);
        DayTomorrowCount.Text = planned > 0 ? planned.ToString() : "";
        DayUpcomingCount.Text = later > 0 ? later.ToString() : "";
        // Evenings, a dot nudges toward planning tomorrow while nothing's planned yet.
        PlanNudgeDot.Visibility = _dayView == DayView.Today && planned == 0 && DateTime.Now.Hour >= 17 ? Visibility.Visible : Visibility.Collapsed;

        DailyGoalPlaceholder.Text = _dayView switch
        {
            DayView.Tomorrow => "Plan a task for tomorrow",
            DayView.Upcoming => "Add a task for later",
            _ => "Add a task to My Day"
        };
    }

    // The highlight slides under the tab that's picked, once it's been laid out.
    private void MoveDayPill() => Dispatcher.BeginInvoke(() =>
        Motion.MoveTo(DayTabPill, _dayView switch { DayView.Tomorrow => DayTomorrowTab, DayView.Upcoming => DayUpcomingTab, _ => DayTodayTab }, DayTabs, across: true), DispatcherPriority.Loaded);

    private void MoveGoalToDay(DailyGoal goal, bool tomorrow)
    {
        SetMyDay(goal, !tomorrow);
        goal.Due = tomorrow ? TomorrowKey : null; // saves and syncs the due date
        RefreshGoalViews();
        UpdateDailyProgress();
    }

    // ---------- Daily target ----------

    private int? _dailyTargetMinutes;
    private const double RingSize = 104;
    private const double RingThickness = 10;

    // A study session still ticks on the timer, but its time isn't part of the day's work.
    private int TodayWorkedSeconds => TodayLoggedSeconds() + (IsSessionActive && _activeMode?.IsStudy != true ? _activeSeconds : 0);

    // Today's total on Home, with the ring filling toward the target. Cheap: runs every tick on Home.
    private void UpdateTodayCard()
    {
        var seconds = TodayWorkedSeconds;
        HomeTodayText.Text = FormatSpan(seconds);
        var (done1, all) = (_dailyGoals.Count(g => g.Done), _dailyGoals.Count(g => g.Done || OnMyDay(g)));
        SetLine(HomeTasksText, all == 0 ? null : done1 == all ? $"All {all} tasks done" : $"{done1} of {all} tasks done");

        if (_dailyTargetMinutes is not int target)
        {
            _ringShown = -1;
            DailyTargetArc.Data = null;
            DailyTargetLabel.Text = "+";
            HomeTargetText.Text = "worked today";
            DailyTargetButton.ToolTip = "Set a daily target";
            return;
        }

        var fraction = Math.Min(1, seconds / (target * 60.0));
        var done = fraction >= 1;
        SweepRing(fraction);
        DailyTargetArc.SetResourceReference(Shape.StrokeProperty, done ? "SuccessBrush" : "AccentBrush");
        DailyTargetLabel.Text = done ? "✓" : $"{(int)(fraction * 100)}%";
        HomeTargetText.Text = done ? $"{DurationText.Format(target)} target hit" : $"of {DurationText.Format(target)} today";
        DailyTargetButton.ToolTip = "Change the daily target";
    }

    // The ring sweeps up to today's time when Home opens; after that it creeps along with the clock.
    private double _ringShown = -1;
    private DispatcherTimer? _ringSweep;

    private void SweepRing(double fraction)
    {
        if (_ringSweep?.IsEnabled == true) return; // on its way there already
        if (_ringShown >= 0 && Math.Abs(fraction - _ringShown) < 0.02)
        {
            if (Math.Abs(fraction - _ringShown) < 0.0005 && DailyTargetArc.Data != null) return;
            _ringShown = fraction;
            DailyTargetArc.Data = RingArc(fraction);
            return;
        }

        var from = Math.Max(0, _ringShown);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _ringSweep = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _ringSweep.Tick += (_, _) =>
        {
            var t = Math.Min(1, clock.ElapsedMilliseconds / 700.0);
            _ringShown = from + (fraction - from) * (1 - Math.Pow(1 - t, 3));
            DailyTargetArc.Data = RingArc(_ringShown);
            if (t >= 1) _ringSweep!.Stop();
        };
        _ringSweep.Start();
    }

    private static Geometry? RingArc(double fraction, double size = RingSize, double thickness = RingThickness)
    {
        if (fraction <= 0) return null;
        var radius = (size - thickness) / 2;
        var center = size / 2;
        if (fraction >= 0.9999) return new EllipseGeometry(new Point(center, center), radius, radius);

        var angle = fraction * 2 * Math.PI;
        var figure = new PathFigure { StartPoint = new Point(center, center - radius), IsFilled = false };
        figure.Segments.Add(new ArcSegment(
            new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle)),
            new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        return geometry;
    }

    private void DailyTarget_Click(object sender, RoutedEventArgs e) => PromptDailyTarget();

    private void PromptDailyTarget()
    {
        var now = _dailyTargetMinutes is int current ? $" It's {DurationText.Format(current)} now." : "";
        var dialog = new TextPromptWindow("Daily target", $"How long do you want to work each day? Like 4h or 3:30, or 0 for none.{now}") { Owner = DialogOwner };
        if (dialog.ShowDialog() != true) return;

        var text = dialog.Value.Trim();
        var off = text is "0" or "off" or "none";
        var minutes = DurationText.TryParseMinutes(text);
        if (!off && minutes == null) return;

        _dailyTargetMinutes = off ? null : minutes;
        var settings = _settingsStore.Load();
        settings.DailyTargetMinutes = _dailyTargetMinutes;
        _settingsStore.Save(settings);
        UpdateTodayCard();
        BroadcastDeckState();
    }

    // ---------- Quick capture ----------

    private QuickCaptureWindow? _capture;

    private void ShowQuickCapture()
    {
        if (_capture != null)
        {
            _capture.Activate();
            return;
        }

        LoadDailyPlan(); // past midnight, it belongs to the new day
        var targets = TargetsFor(AllScope).ToList();
        var lists = targets.Select(t => (t.Label, (object)t)).ToList();
        var picked = PickedTarget();
        _capture = new QuickCaptureWindow(lists, targets.FirstOrDefault(t => t.Key == picked.Key));
        _capture.Captured += (text, tag) =>
        {
            var target = tag as ListTarget ?? PickedTarget();
            AddDailyGoal(new DailyGoal { Text = text, Group = target.Group, ProjectId = target.ProjectId, ProjectName = target.Name });
            UpdateDailyProgress();
        };
        _capture.Closed += (_, _) => _capture = null;
        _capture.Show();
    }
}
