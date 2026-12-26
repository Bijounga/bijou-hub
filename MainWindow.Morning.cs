using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub;

// Planning the day: what BijouHub opens on until today is planned, or skipped. Three steps: what has to get done (typed
// in, or ticked), how much time and energy there is, then the day laid out with a time for each thing, beside what each
// video and list has to offer. Nothing is saved until "Save plan". Services.MorningPlan does the thinking.
public partial class MainWindow
{
    private const int PicksShown = 3;       // of each video or list, before "more"
    private const int FirstPicksShown = 7;  // on the first step
    private const int VideosShown = 3;
    private const int DayStartsAt = 4;      // before this, it's still the night before
    private const double PlanBesideAt = 860;

    private enum DayStep { Tasks = 1, Time, Plan }

    // The day as it's being planned.
    private sealed class DayDraft
    {
        public DayStep Step = DayStep.Tasks;
        public DateTime Date = DateTime.Today;
        public int Minutes = 120;
        public (int Minutes, bool SameWeekday)? Usual;
        public Energy Energy = Energy.Normal;
        public bool Planning => Step == DayStep.Plan;
        public bool Again;                                 // the rest of a day that was planned before
        public int Later;                                  // the start, put off by this many minutes
        public readonly List<CalendarEvent> Said = new();  // fixed things typed in just now
        public readonly List<Pick> Typed = new();          // and things to do
        public List<Pick> Offered = new();
        public List<Pick> Plan = new();
        public HashSet<string> Released = new();           // blocks that are laid out again
        public readonly HashSet<string> Opened = new();    // groups showing all they have
        public readonly HashSet<string> Wanted = new();    // ticked by hand, by key: it stays so whichever step is up
        public readonly HashSet<string> Unwanted = new();

        public bool Has(Pick pick) => Planning ? Plan.Contains(pick) : Wanted.Contains(pick.Key) || pick.Mine && !Unwanted.Contains(pick.Key);

        public void Set(Pick pick, bool on)
        {
            (on ? Unwanted : Wanted).Remove(pick.Key);
            (on ? Wanted : Unwanted).Add(pick.Key);
            if (!on) Plan.Remove(pick);
            else if (Planning && !Plan.Contains(pick)) Plan.Add(pick);
        }
    }

    private DayDraft? _day;
    private bool _openOnDay = true;

    // ---------- When it comes up ----------

    private void InitMorning()
    {
        _openOnDay = _settingsStore.Load().OpenOnMyDay;
        OpenOnDayItem.IsChecked = _openOnDay;
        MorningPanel.SizeChanged += (_, _) => FitMorning();
        PlanDayButton.MouseEnter += (_, _) => Motion.Nudge(PlanDayArrow, 5);
        PlanDayButton.MouseLeave += (_, _) => Motion.Nudge(PlanDayArrow, 0);
        // Brought back from the tray. Asked a moment later, so a click that goes to some page isn't overruled.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded)
                Dispatcher.BeginInvoke(() => { if (IsVisible && HomePanel.Visibility == Visibility.Visible) OfferMorning(DateTime.Now); }, DispatcherPriority.Loaded);
        };
    }

    private void OpenOnDay_Click(object sender, RoutedEventArgs e)
    {
        _openOnDay = !_openOnDay;
        var settings = _settingsStore.Load();
        settings.OpenOnMyDay = _openOnDay;
        _settingsStore.Save(settings);
        OpenOnDayItem.IsChecked = _openOnDay;
    }

    // The window just opened.
    public void OpenOnMyDay() => OfferMorning(DateTime.Now);

    // Shows the page if today isn't planned yet (here or on another computer) and wasn't skipped. `once`: not if it
    // came up today already, for when nobody opened anything.
    private bool OfferMorning(DateTime now, bool once = false)
    {
        if (!_openOnDay || now.Hour < DayStartsAt || IsSessionActive) return false;
        if (MorningPanel.Visibility == Visibility.Visible && _day?.Date == now.Date) return false; // it's up
        LoadDailyPlan();
        if (_today?.Planned == true) return false;
        var settings = _settingsStore.Load();
        if (settings.DaySkippedOn == TodayKey || (once && settings.DayAskedOn == TodayKey)) return false;
        settings.DayAskedOn = TodayKey;
        _settingsStore.Save(settings);
        ShowMorning();
        return true;
    }

    // Back at a PC that was asleep, or left alone, overnight: the same as starting it.
    private static readonly TimeSpan AwayAtLeast =
        TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("BIJOUHUB_AWAY_SECONDS"), out var seconds) ? seconds : 2 * 60 * 60);

    private DateTime _lastSeen = DateTime.Now;
    private bool _cameBack;
    private readonly Func<bool> _busy = InFullScreen;

    private void NoticeReturn(DateTime now)
    {
        var seen = now - IdleTimeService.GetIdleTime();
        var away = seen - _lastSeen;
        if (seen > _lastSeen) _lastSeen = seen;
        if (away >= AwayAtLeast) _cameBack = true;
        if (!_cameBack || _busy()) return; // after the game, or the film
        _cameBack = false;
        if (OfferMorning(now, once: true)) BringToFront();
    }

    // Something has the whole screen (a game, a film, a presentation): not the moment.
    private static bool InFullScreen() => SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    // ---------- Starting on it ----------

    private void ShowMorning(bool again = false)
    {
        HideAllPanels();
        ClearSidebarSelection();
        MorningPanel.Visibility = Visibility.Visible;
        SetNavHighlight();
        _detailProject = null;
        UpdateNotesPanelVisibility();

        LoadDailyPlan();
        RefreshEvents();
        var now = DateTime.Now;
        var usual = MorningPlan.Usual(_logService.GetAll(), now);
        _day = new DayDraft { Again = again, Usual = usual };
        _day.Minutes = MorningPlan.Nearest(_dailyTargetMinutes ?? usual?.Minutes ?? 120, LengthsLeft(now));
        if (again) PlanAgain(now);
        else LookForPicks(now);
        DrawMorning(arriving: true);
        MorningScroll.ScrollToTop();
        TypeHere();
    }

    // Ready to type in what's on today, without clicking the box first.
    private void TypeHere() => Dispatcher.BeginInvoke(() =>
    {
        if (MorningPanel.IsVisible && _day != null) Within<TextBox>(MorningHost).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "DaySaidBox")?.Focus();
    }, DispatcherPriority.Input);

    // On to a step, or back to one.
    private void GoToStep(DayStep step)
    {
        var day = _day!;
        if (_saidPending?.Invoke() is { } typed && typed.Trim().Length > 0) TakeSaid(typed); // it counts, added or not
        if (step == day.Step) { DrawMorning(); return; }
        var back = step < day.Step;
        if (step == DayStep.Plan) MakePlan();
        else day.Step = step;
        DrawMorning();
        MorningScroll.ScrollToTop();
        Motion.SlideFrom(MorningHost, back ? -48 : 48, 0, Motion.Medium);
        Motion.Fade(MorningHost, ms: Motion.Medium);
        if (step == DayStep.Tasks) TypeHere();
        // Enter goes on from here, too.
        if (step == DayStep.Time) Dispatcher.BeginInvoke(() => _onward?.Focus(), DispatcherPriority.Input);
    }

    private static List<int> LengthsLeft(DateTime now)
    {
        var left = (now.Date.AddDays(1) - now).TotalMinutes;
        var lengths = MorningPlan.Lengths.Where(l => l <= left).ToList();
        return lengths.Count > 0 ? lengths : new List<int> { MorningPlan.Lengths[0] };
    }

    // How much a task still wants today, if it has a daily pace.
    private int? PaceLeft(DailyGoal goal) =>
        _paces.FirstOrDefault(p => p.Key == goal.StableKey && p.Rhythm != PaceRhythm.Weekly) is { } pace
        && PaceProgress.For(pace, _logService.GetAll(), 0, DateTime.Now) is { Active: true, Done: false } progress ? progress.RemainingMinutes : null;

    // The calendar as it would be: without the blocks being laid out again, with what was just typed in.
    private List<CalendarEvent> DraftEvents() => _events.Where(e => !_day!.Released.Contains(e.Id)).Concat(_day!.Said).ToList();

    private void LookForPicks(DateTime now)
    {
        _day!.Offered = _day.Typed.Concat(MorningPlan.Candidates(_dailyGoals, _projects, LeadVideos(), DraftEvents(), PaceLeft, now, _day.Energy)).ToList();
    }

    // What was ticked and typed, and the best of the rest for the time that's left.
    private void MakePlan()
    {
        var now = DateTime.Now;
        var day = _day!;
        RefreshEvents();
        foreach (var typed in day.Typed) typed.Minutes = Math.Max(15, MorningPlan.Sitting(day.Energy).Other);
        LookForPicks(now);
        foreach (var pick in day.Offered) pick.Picked = day.Wanted.Contains(pick.Key);
        var already = DraftEvents().Where(e => e.TaskKey != null && e.Start.Date == now.Date && e.End > now).Sum(e => e.Minutes);
        day.Plan = MorningPlan.Choose(day.Offered.Where(p => !day.Unwanted.Contains(p.Key)).ToList(), day.Minutes, day.Energy, already);
        day.Step = DayStep.Plan;
    }

    // The rest of a planned day from now on: what's ahead, and what its time went by for, in the order it was in.
    private void PlanAgain(DateTime now)
    {
        var blocks = _events.Where(e => e.Start.Date == now.Date && TaskOf(e) is { Done: false }).OrderBy(e => e.Start).ToList();
        _day!.Released = blocks.Where(e => e.End > now).Select(e => e.Id).ToHashSet();
        LookForPicks(now);
        var last = blocks.GroupBy(e => e.TaskKey!).ToDictionary(g => g.Key, g => g.Last());
        _day.Plan = _day.Offered.Where(p => p.Mine).OrderBy(p => last.TryGetValue(p.Key, out var block) ? block.Start : DateTime.MaxValue).ToList();
        foreach (var pick in _day.Plan)
            if (last.TryGetValue(pick.Key, out var block)) pick.Minutes = Math.Clamp(block.Minutes / 15 * 15, 15, 240);
        _day.Minutes = Math.Max(15, _day.Plan.Sum(p => p.Minutes));
        _day.Step = DayStep.Plan;
    }

    // What was typed: fixed things and things to do. False when there's nothing in it.
    private bool TakeSaid(string text)
    {
        var items = DayInput.Read(text, DateTime.Now);
        foreach (var item in items)
        {
            if (item.Start is { } start)
            {
                _day!.Said.Add(new CalendarEvent { Title = item.Text, Start = start, End = item.End!.Value, Color = EventPalette.Colors[^1] });
                continue;
            }
            if (_day!.Offered.FirstOrDefault(p => Steps.Same(p.Text, item.Text)) is { } known)
            {
                _day.Set(known, true); // it's on a list already
                continue;
            }
            var pick = new Pick { Key = "typed:" + Guid.NewGuid(), Text = item.Text, Typed = true, Minutes = Math.Max(15, MorningPlan.Sitting(_day.Energy).Other), Why = "Added today" };
            _day.Typed.Add(pick);
            _day.Offered.Insert(0, pick);
            _day.Set(pick, true);
        }
        return items.Count > 0;
    }

    // ---------- Drawing it ----------

    private void DrawMorning(bool arriving = false)
    {
        if (_day == null) return;
        // Everything's drawn anew, so whoever is on the keyboard is put back where they were.
        var focused = MorningPanel.IsKeyboardFocusWithin && Keyboard.FocusedElement is DependencyObject at ? AutomationProperties.GetName(at) : null;
        MorningHost.Children.Clear();
        MorningHost.MaxWidth = _day.Planning ? 2000 : 1180;
        _saidPending = null;
        DrawSteps();
        if (_day.Step == DayStep.Tasks) DrawTasksStep();
        else if (_day.Step == DayStep.Time) DrawTimeStep();
        else DrawPlan();
        FitMorning();
        if (arriving) Motion.RiseAll(MorningTiles(), step: _day.Planning ? 30 : 60);
        if (!string.IsNullOrEmpty(focused))
            Dispatcher.BeginInvoke(() => Within<Control>(MorningHost).FirstOrDefault(c => c.Focusable && AutomationProperties.GetName(c) == focused)?.Focus(), DispatcherPriority.Loaded);
    }

    private static IEnumerable<T> Within<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in Within<T>(child)) yield return deeper;
        }
    }

    private static TextBlock Words(string text, double size, string brush = "TextBrush", bool strong = false, Thickness margin = default) =>
        Colored(new TextBlock { Text = text, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = margin }, brush);

    private static TextBlock Colored(TextBlock block, string brush)
    {
        Themed(block, TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static TextBlock Heading(string text, double size)
    {
        var heading = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        Themed(heading, StyleProperty, "HeadingText");
        return heading;
    }

    private static TextBlock SmallHeading(string text, Thickness margin = default)
    {
        var heading = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = margin };
        var prefix = new Run();
        prefix.SetResourceReference(Run.TextProperty, "SectionPrefix");
        heading.Inlines.Add(prefix);
        heading.Inlines.Add(new Run(text));
        return Colored(heading, "MutedTextBrush");
    }

    private static Button Quiet(string text, string name, Action click, string brush = "MutedTextBrush")
    {
        var button = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        Themed(button, StyleProperty, "QuietButton");
        if (brush != "MutedTextBrush") Themed(button, ForegroundProperty, brush);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Accent(string text, string name, Action click)
    {
        var button = new Button { Content = text, FontSize = 16, Padding = new Thickness(30, 14, 30, 14), IsDefault = false };
        Themed(button, StyleProperty, "AccentButton");
        Motion.SetPress(button, true);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    // One of a few answers, with a line under it saying what it means, if it needs one.
    private Button Choice(string text, string? under, bool selected, string name, Action click)
    {
        var words = new StackPanel();
        words.Children.Add(Words(text, 15.5, selected ? "AccentBrush" : "TextBrush", selected));
        if (under != null) words.Children.Add(Words(under, 13, "MutedTextBrush", margin: new Thickness(0, 1, 0, 0)));
        else words.HorizontalAlignment = HorizontalAlignment.Center;
        var face = new Border { BorderThickness = new Thickness(selected ? 1.5 : 1), Padding = new Thickness(selected ? 15.5 : 16, selected ? 8.5 : 9, selected ? 15.5 : 16, selected ? 8.5 : 9), Child = words };
        Themed(face, Border.CornerRadiusProperty, "RowRadius");
        Themed(face, Border.BackgroundProperty, selected ? "PickedBrush" : "SegmentTrackBrush");
        var button = new Button { Content = face, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 8), Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) } };
        Motion.SetPress(button, true);
        void Edge()
        {
            if (selected || button.IsMouseOver || button.IsKeyboardFocused) Themed(face, Border.BorderBrushProperty, "AccentBrush");
            else face.BorderBrush = Brushes.Transparent;
        }
        Edge();
        button.MouseEnter += (_, _) => Edge();
        button.MouseLeave += (_, _) => Edge();
        button.IsKeyboardFocusedChanged += (_, _) => Edge();
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetItemStatus(button, selected ? "selected" : "");
        button.Click += (_, _) => click();
        return button;
    }

    private static string PartOfDay(DateTime now) => now.Hour switch { < DayStartsAt => "Up late", < 12 => "Good morning", < 17 => "Good afternoon", _ => "Good evening" };

    private static ContentControl Tile(UIElement content, Thickness? padding = null)
    {
        var tile = new ContentControl { Content = content, Padding = padding ?? new Thickness(22, 18, 22, 20) };
        Themed(tile, StyleProperty, "TileStyle");
        return tile;
    }

    private static TextBlock Number(string text, double size, string brush = "TextBrush")
    {
        var number = Words(text, size, brush, strong: true);
        Themed(number, TextBlock.FontFamilyProperty, "NumberFont");
        return number;
    }

    // ---------- The steps ----------

    // Along the top: which step this is, with a way to each of them, and the way out.
    private void DrawSteps()
    {
        var day = _day!;
        MorningBar.Children.Clear();
        MorningBar.Visibility = day.Again ? Visibility.Collapsed : Visibility.Visible;
        if (day.Again) return;

        var skip = new Button { Content = "Skip today", Padding = new Thickness(18, 9, 18, 9), FontSize = 14.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Straight to Home. You're not asked again today." };
        Motion.SetPress(skip, true);
        AutomationProperties.SetName(skip, "Skip today");
        skip.Click += (_, _) => SkipDay();
        MorningBar.Children.Add(skip);

        var steps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (step, name) in new[] { (DayStep.Tasks, "Tasks"), (DayStep.Time, "Time"), (DayStep.Plan, "Your day") })
        {
            var (now, done) = (step == day.Step, step < day.Step);
            if (step > DayStep.Tasks)
            {
                var line = new Border { Width = 26, Height = 2, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
                Themed(line, Border.BackgroundProperty, step <= day.Step ? "AccentBrush" : "SegmentTrackBrush");
                steps.Children.Add(line);
            }
            var number = Words(done ? "\uE73E" : ((int)step).ToString(), done ? 12 : 13.5, now || done ? "AccentBrush" : "MutedTextBrush", strong: true);
            if (done) Themed(number, StyleProperty, "IconGlyph");
            number.HorizontalAlignment = HorizontalAlignment.Center;
            number.VerticalAlignment = VerticalAlignment.Center;
            var mark = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(now ? 2 : 1), Child = number };
            Themed(mark, Border.BackgroundProperty, now ? "PickedBrush" : "SegmentTrackBrush");
            if (now || done) Themed(mark, Border.BorderBrushProperty, "AccentBrush");
            var words = Words(name, 14.5, now ? "TextBrush" : "MutedTextBrush", strong: now, margin: new Thickness(9, 0, 0, 0));
            words.VerticalAlignment = VerticalAlignment.Center;
            var go = Quiet("", $"Step {(int)step}: {name}", () => GoToStep(step));
            go.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, words } };
            AutomationProperties.SetItemStatus(go, now ? "current" : done ? "done" : "");
            steps.Children.Add(go);
        }
        MorningBar.Children.Add(steps);
        FitSteps();
    }

    // The steps in the middle, or at the left where the way out would be on top of them.
    private void FitSteps()
    {
        if (MorningBar.Children.OfType<StackPanel>().FirstOrDefault() is { } steps)
            steps.HorizontalAlignment = MorningPanel.ActualWidth >= 700 ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    private static StackPanel StepHead(string over, string title, string under) => new()
    {
        Margin = new Thickness(4, 0, 0, 24),
        Children = { Words(over, 17, "AccentBrush", strong: true), Heading(title, 42), Words(under, 16, "MutedTextBrush", margin: new Thickness(1, 4, 0, 0)) }
    };

    private void AddStep(FrameworkElement head, UIElement left, UIElement right, params Button[] foot)
    {
        _questions = new Grid();
        foreach (var part in new[] { left, right }) _questions.Children.Add(Tile(part, new Thickness(24, 20, 24, 24)));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 24) };
        foreach (var button in foot)
        {
            if (row.Children.Count > 0) button.Margin = new Thickness(14, 0, 0, 0);
            row.Children.Add(button);
        }
        _onward = foot[0];
        foreach (var part in new FrameworkElement[] { head, _questions, row }) MorningHost.Children.Add(part);
    }

    // First: what has to get done today. Typed in, or ticked.
    private void DrawTasksStep()
    {
        var day = _day!;
        var now = DateTime.Now;
        void Next() => GoToStep(DayStep.Time);

        var typed = new StackPanel { Children = { Question("Type it in") } };
        typed.Children.Add(SaidBox("call mom, gym at 6, class 2-4pm", "Anything else on today", whenEmpty: Next));
        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var said in day.Said.OrderBy(e => e.Start))
            chips.Children.Add(SaidChip($"{said.Title}  {Clock(said.Start)} to {Clock(said.End)}", said.Title, () => day.Said.Remove(said)));
        foreach (var pick in day.Typed)
            chips.Children.Add(SaidChip(pick.Text, pick.Text, () => { day.Typed.Remove(pick); day.Offered.Remove(pick); day.Set(pick, false); }));
        // The same things as a week ago (a class, a shift), a click away.
        foreach (var before in _events.Where(e => e.Start.Date == now.Date.AddDays(-7) && e.TaskKey == null && e.Title.Length > 0 && e.End.AddDays(7) > now)
                     .Where(e => !DraftEvents().Any(x => x.Start.Date == now.Date && Steps.Same(x.Title, e.Title))).OrderBy(e => e.Start).Take(4).ToList())
        {
            var add = Quiet($"＋  {before.Title}, {Clock(before.Start)}, like last week", "Add " + before.Title + " like last week", () =>
            {
                var copy = before.Clone();
                (copy.Id, copy.Start, copy.End) = (Guid.NewGuid().ToString(), before.Start.AddDays(7), before.End.AddDays(7));
                day.Said.Add(copy);
                DrawMorning();
            }, "AccentBrush");
            chips.Children.Add(add);
        }
        if (chips.Children.Count > 0) typed.Children.Add(chips);
        var set = _events.Where(e => e.Start.Date == now.Date && e.End > now).OrderBy(e => e.Start).ToList();
        if (set.Count > 0)
        {
            typed.Children.Add(Words("On your calendar already", 13, "MutedTextBrush", margin: new Thickness(2, 14, 0, 6)));
            foreach (var ev in set)
            {
                var line = new DockPanel { Margin = new Thickness(2, 3, 0, 3) };
                var bar = new Border { Width = 5, CornerRadius = new CornerRadius(2.5), Margin = new Thickness(0, 1, 10, 1), Background = HexBrush(ev.Color) };
                var at = Words(Clock(ev.Start), 14, "MutedTextBrush", margin: new Thickness(10, 0, 0, 0));
                DockPanel.SetDock(bar, Dock.Left);
                DockPanel.SetDock(at, Dock.Right);
                line.Children.Add(bar);
                line.Children.Add(at);
                line.Children.Add(Words(ev.Title.Length == 0 ? "(No title)" : ev.Title, 14.5));
                typed.Children.Add(line);
            }
        }

        var list = new StackPanel { Children = { Question("Or pick from your tasks") } };
        var picks = day.Offered.Where(p => !p.Typed).ToList();
        var shown = day.Opened.Contains(AllPicks) ? picks : picks.Where((p, i) => i < FirstPicksShown || day.Has(p)).ToList();
        foreach (var pick in shown) list.Children.Add(PickRow(pick, sayWhere: true));
        if (picks.Count == 0) list.Children.Add(Words("No open tasks, and no video has a next step.", 14.5, "MutedTextBrush"));
        if (shown.Count < picks.Count)
        {
            var more = Quiet($"{picks.Count - shown.Count} more", "Show all your tasks", () => { day.Opened.Add(AllPicks); DrawMorning(); });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(22, 2, 0, 0);
            list.Children.Add(more);
        }

        AddStep(StepHead($"{PartOfDay(now)}, it's {now:dddd, MMMM d}", "What has to get done today?", "Not sure? Leave it. The best next things get picked for you."), typed, list, Accent("Next", "Next", Next));
    }

    // Then: how much of a day it is. Both have an answer already, so it can be one click.
    private void DrawTimeStep()
    {
        var day = _day!;
        var now = DateTime.Now;

        // The answer big, the choices under it.
        var time = new StackPanel { Children = { Question("How long do you want to work?") } };
        time.Children.Add(Number(DurationText.Format(day.Minutes), 64, "AccentBrush"));
        time.Children.Add(Words(day.Usual is not { } usual ? "today"
            : usual.SameWeekday ? $"On a {now:dddd} you usually get about {DurationText.Format(usual.Minutes)} in." : $"You usually get about {DurationText.Format(usual.Minutes)} in.", 14, "MutedTextBrush", margin: new Thickness(2, 0, 0, 16)));
        var lengths = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -8, -8) };
        foreach (var minutes in LengthsLeft(now))
            lengths.Children.Add(Choice(DurationText.Format(minutes), null, day.Minutes == minutes, "Work for " + DurationText.Format(minutes), () => { day.Minutes = minutes; DrawMorning(); }));
        time.Children.Add(lengths);

        var energy = new StackPanel { Children = { Question("How's your energy?") } };
        foreach (var (level, what) in new[] { (Energy.Low, "Short sittings, three at most"), (Energy.Normal, "An hour at a time"), (Energy.High, "Long sittings, big stuff") })
        {
            var choice = Choice(level.ToString(), what, day.Energy == level, $"{level} energy", () => { day.Energy = level; DrawMorning(); });
            choice.Margin = new Thickness(0, 0, 0, 8);
            energy.Children.Add(choice);
        }

        var ticked = day.Offered.Count(day.Has);
        AddStep(StepHead(ticked == 0 ? "Nothing picked, that's fine" : ticked == 1 ? "1 thing picked" : $"{ticked} things picked", "How much can you do today?", "Then each thing gets a time."),
            time, energy, Accent("Lay out my day", "Lay out my day", () => GoToStep(DayStep.Plan)), Quiet("Back", "Back to the tasks", () => GoToStep(DayStep.Tasks)));
    }

    private static TextBlock Question(string text)
    {
        var question = Heading(text, 19);
        question.Margin = new Thickness(0, 0, 0, 14);
        return question;
    }

    private Grid? _questions;
    private Button? _onward;

    // What arrives one after another when the page opens.
    private IEnumerable<FrameworkElement> MorningTiles() => _day is { Planning: true }
        ? new[] { _morningPlanSide! }.Concat(_offerCards)
        : MorningHost.Children.OfType<FrameworkElement>().SelectMany(e => e == _questions ? _questions.Children.OfType<FrameworkElement>() : new[] { e });

    private void SkipDay()
    {
        var settings = _settingsStore.Load();
        settings.DaySkippedOn = TodayKey;
        _settingsStore.Save(settings);
        _day = null;
        ShowHome();
        ShowUndo("Skipped for today. It's at the top right if you change your mind.", null);
    }

    // Where the rest of the day is typed in. Enter takes it; Enter with nothing in it goes on.
    private FrameworkElement SaidBox(string hint, string name, Action? whenEmpty)
    {
        var box = new TextBox { FontSize = 15, MinHeight = 42, Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, "DaySaidBox");
        var ghost = Words(hint, 15, "MutedTextBrush", margin: new Thickness(15, 0, 0, 0));
        ghost.IsHitTestVisible = false;
        ghost.VerticalAlignment = VerticalAlignment.Center;
        ghost.TextWrapping = TextWrapping.NoWrap;
        void Take()
        {
            if (TakeSaid(box.Text)) DrawMorning();
            else whenEmpty?.Invoke();
        }
        var add = new Button { Content = "Add", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(add, "Add to today");
        add.Click += (_, _) => Take();
        box.TextChanged += (_, _) =>
        {
            ghost.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            add.Visibility = box.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Take();
        };
        // Typed but not added yet: it still counts when going on.
        _saidPending = () => box.Text;
        DockPanel.SetDock(add, Dock.Right);
        return new DockPanel { Children = { add, new Grid { Children = { box, ghost } } } };
    }

    private Func<string>? _saidPending;

    private Border SaidChip(string text, string name, Action remove)
    {
        var gone = Quiet("✕", "Take out " + name, () => { remove(); DrawMorning(); });
        gone.Padding = new Thickness(5, 1, 5, 1);
        gone.Margin = new Thickness(6, 0, 0, 0);
        var words = Words(text, 14);
        words.VerticalAlignment = VerticalAlignment.Center;
        var chip = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 5, 5, 5), Margin = new Thickness(0, 0, 8, 6), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { words, gone } } };
        Themed(chip, Border.BackgroundProperty, "SegmentTrackBrush");
        Themed(chip, Border.BorderBrushProperty, "BorderBrush");
        return chip;
    }

    // ---------- The day, laid out ----------

    private (List<PlanSlot> Slots, List<Pick> Left) LayOutDraft()
    {
        var left = new List<Pick>();
        var slots = MorningPlan.LayOut(_day!.Plan, DraftEvents(), DateTime.Now.AddMinutes(_day.Later), left);
        return (slots, left);
    }

    private void DrawPlan()
    {
        var day = _day!;
        var now = DateTime.Now;
        var (slots, left) = LayOutDraft();
        var mine = slots.Where(s => s.Pick != null || s.Event!.TaskKey != null && s.End > now).ToList();
        var minutes = mine.Sum(s => (int)(s.End - s.Start).TotalMinutes);

        // The plan.
        var plan = new StackPanel();
        plan.Children.Add(Words(day.Again ? "The rest of your day" : "Your day", 14, "AccentBrush", strong: true));
        plan.Children.Add(Heading(mine.Count == 0 ? "Nothing in it yet" : $"{DurationText.Format(minutes)} of work, done by {Clock(mine.Max(s => s.End))}", 27));
        var over = minutes - day.Minutes;
        var note = mine.Count == 0 ? "Tick something you want to do, or type it in."
            : !day.Again && over >= 30 ? $"That's {DurationText.Format(over)} more than you said."
            : null;
        if (note != null) plan.Children.Add(Words(note, 14, "MutedTextBrush", margin: new Thickness(0, 3, 0, 0)));

        // The same list as before when only something in it changed, so its rows can slide.
        var list = _morningRows ??= new Controls.SlidePanel { Margin = new Thickness(-8, 14, -6, 0) };
        if (list.Parent is Panel was) was.Children.Remove(list);
        list.Children.Clear();
        // Tasks due at a set time today are on it as they are.
        var timed = _dailyGoals.Where(g => !g.Done && g.DueAt is { } at && at.Date == now.Date && at >= now && !_events.Any(e => e.TaskKey == g.StableKey && e.Start.Date == now.Date)).ToList();
        foreach (var row in slots.Where(s => s.End > now).Select(s => (At: s.Start, Row: (UIElement)DayRow(s)))
                     .Concat(timed.Select(g => (At: g.DueAt!.Value, Row: (UIElement)DueRow(g)))).OrderBy(r => r.At))
            list.Children.Add(row.Row);
        plan.Children.Add(list);
        if (left.Count > 0) plan.Children.Add(NoRoom(left));

        var foot = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        var go = Accent("Save plan", "Save plan", StartDay);
        go.Margin = new Thickness(0, 0, 12, 0);
        foot.Children.Add(go);
        if (mine.Count > 0)
        {
            if (day.Later > 0) foot.Children.Add(Quiet("Earlier", "Start 30 minutes earlier", () => { day.Later -= 30; DrawMorning(); }));
            foot.Children.Add(Quiet("Start 30 min later", "Start 30 minutes later", () => { day.Later += 30; DrawMorning(); }));
        }
        if (day.Again) foot.Children.Add(Quiet("Never mind", "Keep the plan as it was", () => { _day = null; ShowHome(); }));
        else foot.Children.Add(Quiet("Back", "Back to time and energy", () => GoToStep(DayStep.Time)));
        plan.Children.Add(foot);
        var card = new ContentControl { Content = plan, Padding = new Thickness(26, 22, 24, 24) };
        Themed(card, StyleProperty, "LeadCard");

        // What there is to choose from.
        _offerCards = PickGroups().ToList();
        if (day.Offered.Count == 0)
            _offerCards.Add(Words("No open tasks, and no video has a next step. Type what you want to do.", 14.5, "MutedTextBrush", margin: new Thickness(2, 0, 0, 12)));
        var more = SaidBox("Add a task, or \"gym at 6\"", "Add something else to today", whenEmpty: null);
        more.Margin = new Thickness(0, 0, 0, TileGap);
        _offerHead = more;
        _offerColumns = new Grid();
        _offerShape = 0;

        _morningPlanSide = card;
        _morningOfferSide = new StackPanel { Children = { more, _offerColumns } };
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(TileGap + 4), new GridLength(1.25, GridUnitType.Star) }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        for (var i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(card);
        grid.Children.Add(_morningOfferSide);
        MorningHost.Children.Add(grid);
    }

    // Things that don't fit before midnight: said before the plan is saved, with a way out.
    private FrameworkElement NoRoom(List<Pick> left)
    {
        var day = _day!;
        var words = new StackPanel();
        words.Children.Add(Words(left.Count == 1 ? $"No time left today for {left[0].Text}" : $"No time left today for {left.Count} tasks: {string.Join(", ", left.Select(p => p.Text))}", 14.5, strong: true));
        words.Children.Add(Words(left.Count == 1 ? "Saved like this, it's on My Day without a time." : "Saved like this, they're on My Day without a time.", 13, "MutedTextBrush"));
        var ways = new WrapPanel { Margin = new Thickness(-8, 5, 0, 0) };
        if (day.Plan.Any(p => p.Minutes > 15))
            ways.Children.Add(Quiet("Make the others shorter", "Make the others shorter", () =>
            {
                while (LayOutDraft().Left.Count > 0 && day.Plan.Where(p => p.Minutes > 15).MaxBy(p => p.Minutes) is { } longest) longest.Minutes -= 15;
                DrawMorning();
            }, "AccentBrush"));
        ways.Children.Add(Quiet(left.Count == 1 ? "Take it out" : "Take them out", "Take out what doesn't fit", () => { foreach (var pick in left) day.Set(pick, false); DrawMorning(); }, "AccentBrush"));
        words.Children.Add(ways);
        var strip = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 7), Margin = new Thickness(0, 12, 0, 0), Child = words };
        Themed(strip, Border.BorderBrushProperty, "HazardBrush");
        Themed(strip, Border.CornerRadiusProperty, "RowRadius");
        return strip;
    }

    private FrameworkElement? _morningPlanSide, _morningOfferSide, _offerHead;
    private List<FrameworkElement> _offerCards = new();
    private Grid? _offerColumns;
    private int _offerShape;
    private Controls.SlidePanel? _morningRows;

    // The first steps two across, in the middle of the page; the plan beside its choices, which fill as many
    // columns as there's room for. On an upright monitor it all goes under each other.
    private void FitMorning()
    {
        var width = MorningPanel.ActualWidth;
        if (_day == null || width <= 0) return;
        FitSteps();
        MorningHost.VerticalAlignment = _day.Planning ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (!_day.Planning)
        {
            if (_questions == null) return;
            var across = width >= 760;
            Split(_questions, across ? 2 : 1);
            for (var i = 0; i < 2; i++)
            {
                var tile = (FrameworkElement)_questions.Children[i];
                Place(tile, row: across ? 0 : i, column: across ? i : 0, span: 1);
                tile.Margin = new Thickness(0, 0, across && i == 0 ? TileGap : 0, across || i == 1 ? 0 : TileGap);
            }
            return;
        }
        if (_morningPlanSide == null || _morningOfferSide == null || _offerColumns == null) return;
        var beside = width >= PlanBesideAt;
        Place(_morningPlanSide, row: 0, column: 0, span: beside ? 1 : 3);
        Place(_morningOfferSide, row: beside ? 0 : 1, column: beside ? 2 : 0, span: beside ? 1 : 3);
        _morningPlanSide.VerticalAlignment = VerticalAlignment.Top;
        var share = width < 1150 ? 0.68 : width < 1500 ? 0.95 : 1.25; // what the choices get for each part of the plan
        if (_morningPlanSide.Parent is Grid halves) halves.ColumnDefinitions[2].Width = new GridLength(share, GridUnitType.Star);
        _morningOfferSide.Margin = new Thickness(0, beside ? 0 : TileGap, 0, 0);

        var room = beside ? width * share / (1 + share) : width;
        var columns = Math.Clamp((int)(room / 330), 1, 4);
        if (columns == _offerShape) return;
        _offerShape = columns;
        foreach (var old in _offerColumns.Children.OfType<StackPanel>()) old.Children.Clear();
        _offerColumns.Children.Clear();
        Split(_offerColumns, columns);
        var stacks = Enumerable.Range(0, columns).Select(i => new StackPanel { Margin = new Thickness(0, 0, i < columns - 1 ? TileGap : 0, 0) }).ToList();
        for (var i = 0; i < columns; i++)
        {
            Grid.SetColumn(stacks[i], i);
            _offerColumns.Children.Add(stacks[i]);
        }
        // Each card goes under the shortest column so far.
        var tall = new double[columns];
        foreach (var card in _offerCards)
        {
            card.Measure(new Size(room / columns - TileGap, double.PositiveInfinity));
            var shortest = Array.IndexOf(tall, tall.Min());
            stacks[shortest].Children.Add(card);
            tall[shortest] += card.DesiredSize.Height;
        }
    }

    private static void Split(Grid grid, int columns)
    {
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (columns == 1) for (var i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private Grid RowGrid(DateTime at, Brush? color, string title, string? under, bool fixedThing)
    {
        var grid = new Grid();
        foreach (var width in new[] { new GridLength(80), new GridLength(18), new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var time = Words(Clock(at), 14.5, fixedThing ? "MutedTextBrush" : "AccentBrush", strong: !fixedThing);
        time.VerticalAlignment = VerticalAlignment.Center;
        time.TextWrapping = TextWrapping.NoWrap;
        var dot = new Border { Width = 5, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
        if (color != null) dot.Background = color;
        else Themed(dot, Border.BackgroundProperty, "HazardBrush");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Words(title, 15.5, fixedThing ? "MutedTextBrush" : "TextBrush"));
        if (!string.IsNullOrEmpty(under)) words.Children.Add(Words(under, 13, "MutedTextBrush", margin: new Thickness(0, 1, 0, 0)));
        Grid.SetColumn(dot, 1);
        Grid.SetColumn(words, 2);
        foreach (var part in new UIElement[] { time, dot, words }) grid.Children.Add(part);
        return grid;
    }

    private static Border RowFace(Grid content, FrameworkElement? controls)
    {
        var face = new Border { Padding = new Thickness(10, 7, 6, 7), Background = Brushes.Transparent, Child = content };
        Themed(face, Border.CornerRadiusProperty, "RowRadius");
        if (controls == null) return face;
        Grid.SetColumn(controls, 3);
        content.Children.Add(controls);
        void Light()
        {
            var on = face.IsMouseOver || face.IsKeyboardFocusWithin;
            if (on) Themed(face, Border.BackgroundProperty, "CardHoverBrush");
            else face.Background = Brushes.Transparent;
            controls.Opacity = on ? 1 : 0.7;
        }
        face.MouseEnter += (_, _) => Light();
        face.MouseLeave += (_, _) => Light();
        face.IsKeyboardFocusWithinChanged += (_, _) => Light();
        Light();
        return face;
    }

    private static Button Small(string text, string name, string tip, Action click, bool enabled = true)
    {
        var button = Quiet(text, name, click);
        button.FontSize = 15;
        button.Padding = new Thickness(8, 4, 8, 4);
        button.ToolTip = tip;
        button.IsEnabled = enabled;
        return button;
    }

    private Border DayRow(PlanSlot slot)
    {
        var day = _day!;
        if (slot.Pick is not { } pick)
        {
            var ev = slot.Event!;
            var title = ev.Title.Length == 0 ? "(No title)" : ev.Title;
            var length = ActivityCalendar.Duration((int)(slot.End - slot.Start).TotalSeconds);
            var row = RowGrid(slot.Start, HexBrush(ev.Color), title, day.Said.Contains(ev) ? length : $"{length}  ·  on your calendar", fixedThing: ev.TaskKey == null);
            return Slot(RowFace(row, day.Said.Contains(ev) ? Small("✕", "Take out " + title, "Take it out", () => { day.Said.Remove(ev); DrawMorning(); }) : null), slot, ev.Id);
        }

        var at = day.Plan.IndexOf(pick);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        controls.Children.Add(Small("−", "Shorter: " + pick.Text, "15 minutes less", () => { pick.Minutes -= 15; DrawMorning(); }, pick.Minutes > 15));
        var time = Words(DurationText.Format(pick.Minutes), 14, margin: new Thickness(1, 0, 1, 0));
        time.VerticalAlignment = VerticalAlignment.Center;
        time.TextAlignment = TextAlignment.Center;
        time.MinWidth = 46;
        time.TextWrapping = TextWrapping.NoWrap;
        controls.Children.Add(time);
        controls.Children.Add(Small("＋", "Longer: " + pick.Text, "15 minutes more", () => { pick.Minutes += 15; DrawMorning(); }, pick.Minutes < 240));
        controls.Children.Add(Small("↑", "Sooner: " + pick.Text, "Do it sooner", () =>
        {
            (day.Plan[at - 1], day.Plan[at]) = (day.Plan[at], day.Plan[at - 1]);
            DrawMorning();
        }, at > 0));
        controls.Children.Add(Small("✕", "Take out " + pick.Text, "Not today", () => { day.Set(pick, false); DrawMorning(); }));
        return Slot(RowFace(RowGrid(slot.Start, HexBrush(PickColor(pick)), pick.Text, string.Join("  ·  ", new[] { pick.Project?.Name ?? (pick.Typed ? null : PickGroup(pick)), pick.Why }.Where(t => !string.IsNullOrEmpty(t))), fixedThing: false), controls), slot, pick);
    }

    // A longer thing takes a little more of the page. Its key lets it slide when the day shifts around it.
    private static Border Slot(Border row, PlanSlot slot, object key)
    {
        row.MinHeight = Math.Min(96, 46 + (slot.End - slot.Start).TotalMinutes * 0.2);
        row.Tag = key;
        return row;
    }

    private Border DueRow(DailyGoal goal)
    {
        var row = RowFace(RowGrid(goal.DueAt!.Value, null, goal.Text, "Due then", fixedThing: true), null);
        row.Tag = goal;
        return row;
    }

    private string PickColor(Pick pick) => pick.Project?.ChannelColor ?? (pick.Task != null ? BlockColor(pick.Task) : EventPalette.Colors[0]);

    private static string PickGroup(Pick pick) => pick.Task == null ? "Added today" : pick.Task.ProjectName is { Length: > 0 } list ? list : GroupLabel(GoogleGoalsSync.GroupOf(pick.Task));

    private const string AllVideos = "\n", AllPicks = "\n\n"; // no video is called that

    // The videos that have something to do, the one to put first on top, then the lists that aren't videos.
    private IEnumerable<FrameworkElement> PickGroups()
    {
        var day = _day!;
        var typed = day.Offered.Where(p => p.Typed).ToList();
        if (typed.Count > 0) yield return PickGroupCard("Added today", null, null, typed);
        var videos = day.Offered.Where(p => p.Project != null).GroupBy(p => p.Project!).OrderBy(g => g.Min(p => p.Rank is < 3 ? 5 : p.Rank)).ThenBy(g => g.Key.DueDate ?? "9").ToList();
        var shown = day.Opened.Contains(AllVideos) ? videos : videos.Where((g, i) => i < VideosShown || g.Any(day.Plan.Contains)).ToList();
        foreach (var video in shown)
        {
            var (done, total) = Steps.Progress(video.Key);
            var due = DueText.Day(video.Key.DueDate) is { } on ? "due " + DueText.DayInSentence(on, DateTime.Today) : null;
            yield return PickGroupCard(video.Key.Name, video.Key.ChannelColor ?? EventPalette.Colors[0],
                string.Join("  ·  ", new[] { total > 0 ? $"{done} of {total} steps" : null, due }.OfType<string>()), video.ToList());
        }
        if (shown.Count < videos.Count)
        {
            var rest = videos.Count - shown.Count;
            var more = Quiet(rest == 1 ? "1 more video" : $"{rest} more videos", "Show the other videos", () => { day.Opened.Add(AllVideos); DrawMorning(); });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(6, -6, 0, 12);
            yield return more;
        }
        foreach (var list in day.Offered.Where(p => p.Project == null && !p.Typed).GroupBy(PickGroup))
            yield return PickGroupCard(list.Key, null, null, list.ToList());
    }

    private FrameworkElement PickGroupCard(string name, string? color, string? detail, List<Pick> picks)
    {
        var day = _day!;
        var head = new DockPanel { Margin = new Thickness(2, 0, 2, 6) };
        if (HexBrush(color) is { } brush)
        {
            var dot = new Ellipse { Width = 9, Height = 9, Fill = brush, Margin = new Thickness(0, 7, 9, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            head.Children.Add(dot);
        }
        var titles = new StackPanel { Children = { Heading(name, 16) } };
        if (!string.IsNullOrEmpty(detail)) titles.Children.Add(Words(detail, 13, "MutedTextBrush", margin: new Thickness(0, 1, 0, 0)));
        head.Children.Add(titles);

        var body = new StackPanel { Children = { head } };
        var shown = day.Opened.Contains(name) ? picks : picks.Where((p, i) => i < PicksShown || day.Plan.Contains(p)).ToList();
        foreach (var pick in shown) body.Children.Add(PickRow(pick));
        if (shown.Count < picks.Count)
        {
            var more = Quiet($"{picks.Count - shown.Count} more", $"Show all of {name}", () => { day.Opened.Add(name); DrawMorning(); });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(22, 0, 0, 0);
            body.Children.Add(more);
        }
        var card = Tile(body, new Thickness(16, 13, 16, 11));
        card.Margin = new Thickness(0, 0, 0, TileGap);
        return card;
    }

    private CheckBox PickRow(Pick pick, bool sayWhere = false)
    {
        var day = _day!;
        var words = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
        words.Children.Add(Words(pick.Text, 14.5));
        var under = string.Join("  ·  ", new[] { sayWhere ? pick.Project?.Name ?? PickGroup(pick) : null, pick.Typed ? null : pick.Why }.OfType<string>());
        if (under.Length > 0) words.Children.Add(Words(under, 13, pick.Late ? "DangerBrush" : "MutedTextBrush"));
        var box = new CheckBox { Content = words, IsChecked = day.Has(pick), Margin = new Thickness(2, 5, 0, 5), VerticalContentAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(box, "Today: " + pick.Text);
        box.Click += (_, _) =>
        {
            day.Set(pick, !day.Has(pick));
            if (day.Planning) DrawMorning(); // the day shifts around it
        };
        return box;
    }

    // ---------- Saving it ----------

    private void StartDay()
    {
        if (_saidPending?.Invoke() is { } typed && typed.Trim().Length > 0) TakeSaid(typed);
        var day = _day!;
        LoadDailyPlan(); // past midnight, it's for the day it is now
        RefreshEvents();
        var (slots, _) = LayOutDraft();

        var goals = new Dictionary<Pick, DailyGoal>();
        foreach (var pick in day.Plan)
        {
            // A task may have been ticked or deleted on the phone while this was open.
            var goal = pick.Task == null ? null : _dailyGoals.Contains(pick.Task) ? pick.Task : _dailyGoals.FirstOrDefault(g => g.StableKey == pick.Key);
            if (pick.Task != null && goal is null or { Done: true }) continue;
            if (goal == null)
            {
                goal = new DailyGoal
                {
                    Text = pick.Text, MyDay = TodayKey, ProjectId = pick.Project?.Id, ProjectName = pick.Project?.Name,
                    Group = pick.Project == null && ScopeGroups().Contains("LIFE") ? "LIFE" : EditingGroup
                };
                AddDailyGoal(goal);
            }
            goals[pick] = goal;
        }
        ChangeTasks(() =>
        {
            foreach (var goal in goals.Values) MyDay.Add(goal, TodayKey);
            foreach (var pick in day.Offered.Where(p => p.Mine && !day.Plan.Contains(p)))
                if (pick.Task is { } off && _dailyGoals.Contains(off)) MyDay.Remove(off, TodayKey);
            if (_today != null) _today.Planned = true;
        });

        var blocks = slots.Where(s => s.Pick != null && goals.ContainsKey(s.Pick)).Select(s => DayPlanner.Block(goals[s.Pick!], s.Start, s.End, BlockColor(goals[s.Pick!]))).ToList();
        _events.RemoveAll(e => day.Released.Contains(e.Id));
        _events.AddRange(day.Said);
        _events.AddRange(blocks);
        _day = null;
        if (_tasksPopout != null) _popoutScope = MyDayScope; // the widget shows the day, too
        ShowHome();
        SaveEvents();
        if (blocks.Count > 0) ShowUndo($"Planned until {Clock(blocks.Max(b => b.End))}. You'll get a nudge when each thing starts.", null);
    }

    // ---------- Ticking a step off by ticking its task ----------

    private void TickStep(DailyGoal goal)
    {
        if (_projects.FirstOrDefault(p => p.Id == goal.ProjectId) is not { } project || Steps.For(goal, project) is not { } step || step.IsComplete == goal.Done) return;
        step.IsComplete = goal.Done;
        _projectStore.Save(_projects);
        _boardBuiltAt = DateTime.MinValue;
        if (_detailProject == project && ProjectDetailPanel.Visibility == Visibility.Visible) RefreshProjectProgress();
    }
}
