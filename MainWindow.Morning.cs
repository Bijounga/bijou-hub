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

// Your day: what BijouHub opens on when the PC starts. Three quick questions (how long, how much energy, what else is
// on), then the day laid out with a time for each thing, and under it what each video and list has to offer. Nothing
// is saved until "Start my day". Services.MorningPlan does the thinking.
public partial class MainWindow
{
    private const int PicksShown = 3;       // of each video or list, before "more"
    private const int VideosShown = 3;
    private const int DayStartsAt = 4;      // before this, it's still the night before
    private const double PlanBesideAt = 860;

    // The day as it's being planned.
    private sealed class DayDraft
    {
        public DateTime Date = DateTime.Today;
        public int Minutes = 120;
        public (int Minutes, bool SameWeekday)? Usual;
        public Energy Energy = Energy.Normal;
        public bool Planning;                              // past the questions
        public bool Again;                                 // the rest of a day that was planned before
        public int Later;                                  // the start, put off by this many minutes
        public readonly List<CalendarEvent> Said = new();  // fixed things typed in just now
        public readonly List<Pick> Typed = new();          // and things to do
        public List<Pick> Offered = new();
        public List<Pick> Plan = new();
        public HashSet<string> Released = new();           // blocks that are laid out again
        public readonly HashSet<string> Opened = new();    // groups showing all they have
    }

    private DayDraft? _day;
    private bool _openOnDay = true;

    // ---------- When it comes up ----------

    private void InitMorning()
    {
        _openOnDay = _settingsStore.Load().OpenOnMyDay;
        OpenOnDayItem.IsChecked = _openOnDay;
        MorningPanel.SizeChanged += (_, e) => { if (e.WidthChanged) FitMorning(); };
        // Brought back from the tray on a new day. Asked a moment later, so a click that goes to some page isn't overruled.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded)
                Dispatcher.BeginInvoke(() => { if (IsVisible && HomePanel.Visibility == Visibility.Visible) OfferMorning(DateTime.Now, once: true); }, DispatcherPriority.Loaded);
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

    // The window just opened: at sign-in, or because it was clicked.
    public void OpenOnMyDay(bool atSignIn) => OfferMorning(DateTime.Now, once: !atSignIn);

    // Shows the page if today isn't planned yet (here or on another computer) and wasn't waved away. `once`: not again
    // if it came up by itself today already.
    private bool OfferMorning(DateTime now, bool once)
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
        FadeIn(MorningPanel);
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
        DrawMorning();
        MorningPanel.ScrollToTop();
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

    private void MakePlan()
    {
        var now = DateTime.Now;
        RefreshEvents();
        LookForPicks(now);
        var already = DraftEvents().Where(e => e.TaskKey != null && e.Start.Date == now.Date && e.End > now).Sum(e => e.Minutes);
        _day!.Plan = MorningPlan.Choose(_day.Offered, _day.Minutes, _day.Energy, already);
        _day.Planning = true;
        DrawMorning(arriving: true);
        MorningPanel.ScrollToTop();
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
        _day.Planning = true;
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
                if (_day.Planning && !_day.Plan.Contains(known)) _day.Plan.Add(known); // it's on a list already
                if (_day.Planning) continue;
            }
            var pick = new Pick { Key = "typed:" + Guid.NewGuid(), Text = item.Text, Typed = true, Minutes = Math.Max(15, MorningPlan.Sitting(_day.Energy).Other), Why = "Added today" };
            _day.Typed.Add(pick);
            if (!_day.Planning) continue;
            _day.Offered.Insert(0, pick);
            _day.Plan.Add(pick);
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
        MorningHost.MaxWidth = _day.Planning ? 1180 : 700;
        if (_day.Planning) DrawPlan();
        else DrawQuestions();
        FitMorning();
        if (arriving) Arrive();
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
        var heading = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = margin };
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
        var button = new Button { Content = text, FontSize = 15, Padding = new Thickness(26, 12, 26, 12), IsDefault = false };
        Themed(button, StyleProperty, "AccentButton");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    // One of a few answers, with a line under it saying what it means, if it needs one.
    private Button Choice(string text, string? under, bool selected, string name, Action click)
    {
        var words = new StackPanel();
        words.Children.Add(Words(text, 15, selected ? "AccentBrush" : "TextBrush", selected));
        if (under != null) words.Children.Add(Words(under, 11.5, "MutedTextBrush", margin: new Thickness(0, 2, 0, 0)));
        var face = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(selected ? 1.5 : 1), Padding = new Thickness(selected ? 15.5 : 16, selected ? 8.5 : 9, selected ? 15.5 : 16, selected ? 8.5 : 9), Child = words };
        Themed(face, Border.BackgroundProperty, selected ? "CardHoverBrush" : "CardBrush");
        Themed(face, Border.BorderBrushProperty, selected ? "AccentBrush" : "BorderBrush");
        var button = new Button { Content = face, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 8), Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) } };
        void Edge() => Themed(face, Border.BorderBrushProperty, selected || button.IsMouseOver || button.IsKeyboardFocused ? "AccentBrush" : "BorderBrush");
        button.MouseEnter += (_, _) => Edge();
        button.MouseLeave += (_, _) => Edge();
        button.IsKeyboardFocusedChanged += (_, _) => Edge();
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetItemStatus(button, selected ? "selected" : "");
        button.Click += (_, _) => click();
        return button;
    }

    private static string PartOfDay(DateTime now) => now.Hour switch { < DayStartsAt => "UP LATE", < 12 => "GOOD MORNING", < 17 => "GOOD AFTERNOON", _ => "GOOD EVENING" };

    // ---------- The questions ----------

    private void DrawQuestions()
    {
        var day = _day!;
        var now = DateTime.Now;
        var host = MorningHost.Children;
        host.Add(Words(PartOfDay(now), 11, "AccentBrush", strong: true, margin: new Thickness(0, 10, 0, 0)));
        host.Add(Heading(now.ToString("dddd, MMMM d"), 32));
        host.Add(Words("Three quick questions, then your day's laid out.", 14, "MutedTextBrush", margin: new Thickness(0, 4, 0, 30)));

        host.Add(Words("How long do you want to work?", 17, strong: true, margin: new Thickness(0, 0, 0, 10)));
        var lengths = new WrapPanel();
        foreach (var minutes in LengthsLeft(now))
            lengths.Children.Add(Choice(DurationText.Format(minutes), null, day.Minutes == minutes, "Work for " + DurationText.Format(minutes), () => { day.Minutes = minutes; DrawMorning(); }));
        host.Add(lengths);
        if (day.Usual is { } usual)
            host.Add(Words(usual.SameWeekday ? $"On a {now:dddd} you usually get about {DurationText.Format(usual.Minutes)} in." : $"You usually get about {DurationText.Format(usual.Minutes)} in.", 12, "MutedTextBrush", margin: new Thickness(2, 0, 0, 0)));

        host.Add(Words("How's your energy?", 17, strong: true, margin: new Thickness(0, 26, 0, 10)));
        var energies = new UniformGrid { Columns = 3, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (energy, what) in new[] { (Energy.Low, "Short sittings, three at most"), (Energy.Normal, "An hour at a time"), (Energy.High, "Long sittings, big stuff") })
            energies.Children.Add(Choice(energy.ToString(), what, day.Energy == energy, $"{energy} energy", () => { day.Energy = energy; DrawMorning(); }));
        host.Add(energies);

        host.Add(Words("Anything else on today?", 17, strong: true, margin: new Thickness(0, 26, 0, 10)));
        host.Add(SaidBox("class 2-4pm, gym at 6, call mom", "Anything else on today", whenEmpty: MakePlan));
        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var said in day.Said.OrderBy(e => e.Start))
            chips.Children.Add(SaidChip($"{said.Title}  {Clock(said.Start)} to {Clock(said.End)}", said.Title, () => day.Said.Remove(said)));
        foreach (var typed in day.Typed)
            chips.Children.Add(SaidChip(typed.Text, typed.Text, () => day.Typed.Remove(typed)));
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
        if (chips.Children.Count > 0) host.Add(chips);
        var set = _events.Where(e => e.Start.Date == now.Date && e.End > now).OrderBy(e => e.Start).ToList();
        if (set.Count > 0)
            host.Add(Words("On your calendar already: " + string.Join(", ", set.Select(e => $"{(e.Title.Length == 0 ? "(No title)" : e.Title)} at {Clock(e.Start)}")) + ".", 12, "MutedTextBrush", margin: new Thickness(2, 10, 0, 0)));

        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 34, 0, 24) };
        foot.Children.Add(Accent("Plan my day", "Lay out my day", MakePlan));
        var no = Quiet("Not today", "Don't plan today", SkipDay);
        no.Margin = new Thickness(14, 0, 0, 0);
        foot.Children.Add(no);
        host.Add(foot);
    }

    private void SkipDay()
    {
        var settings = _settingsStore.Load();
        settings.DaySkippedOn = TodayKey;
        _settingsStore.Save(settings);
        _day = null;
        ShowHome();
    }

    // Where the rest of the day is typed in. Enter takes it; Enter with nothing in it goes on.
    private FrameworkElement SaidBox(string hint, string name, Action? whenEmpty)
    {
        var box = new TextBox { FontSize = 14, Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, "DaySaidBox");
        var ghost = Words(hint, 14, "FaintTextBrush", margin: new Thickness(15, 0, 0, 0));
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
        var words = Words(text, 13);
        words.VerticalAlignment = VerticalAlignment.Center;
        var chip = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 4, 5, 4), Margin = new Thickness(0, 0, 8, 6), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { words, gone } } };
        Themed(chip, Border.BackgroundProperty, "CardBrush");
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
        plan.Children.Add(Words(day.Again ? "THE REST OF YOUR DAY" : "YOUR DAY", 11, "AccentBrush", strong: true));
        plan.Children.Add(Heading(mine.Count == 0 ? "Nothing in it yet" : $"{DurationText.Format(minutes)} of work, done by {Clock(mine.Max(s => s.End))}", 23));
        var over = minutes - day.Minutes;
        var note = mine.Count == 0 ? "Tick something you want to do, or type it in."
            : !day.Again && over >= 30 ? $"That's {DurationText.Format(over)} more than you said."
            : null;
        if (note != null) plan.Children.Add(Words(note, 12.5, "MutedTextBrush", margin: new Thickness(0, 3, 0, 0)));

        var list = new StackPanel { Margin = new Thickness(-8, 14, -6, 0) };
        // Tasks due at a set time today are on it as they are.
        var timed = _dailyGoals.Where(g => !g.Done && g.DueAt is { } at && at.Date == now.Date && at >= now && !_events.Any(e => e.TaskKey == g.StableKey && e.Start.Date == now.Date)).ToList();
        foreach (var row in slots.Where(s => s.End > now).Select(s => (At: s.Start, Row: (UIElement)DayRow(s)))
                     .Concat(timed.Select(g => (At: g.DueAt!.Value, Row: (UIElement)DueRow(g)))).OrderBy(r => r.At))
            list.Children.Add(row.Row);
        plan.Children.Add(list);
        if (left.Count > 0)
            plan.Children.Add(Words($"No room left today for {string.Join(", ", left.Select(p => p.Text))}.", 12.5, "HazardBrush", margin: new Thickness(0, 8, 0, 0)));

        var foot = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        var go = Accent(day.Again ? "Use this plan" : "Start my day", "Start my day", StartDay);
        go.Margin = new Thickness(0, 0, 10, 0);
        foot.Children.Add(go);
        if (mine.Count > 0)
        {
            if (day.Later > 0) foot.Children.Add(Quiet("Earlier", "Start 30 minutes earlier", () => { day.Later -= 30; DrawMorning(); }));
            foot.Children.Add(Quiet("Start 30 min later", "Start 30 minutes later", () => { day.Later += 30; DrawMorning(); }));
        }
        if (day.Again) foot.Children.Add(Quiet("Never mind", "Keep the plan as it was", () => { _day = null; ShowHome(); }));
        else foot.Children.Add(Quiet("Back", "Back to the questions", () => { day.Planning = false; DrawMorning(); }));
        plan.Children.Add(foot);
        var card = new ContentControl { Content = plan, Padding = new Thickness(22, 20, 20, 20) };
        Themed(card, StyleProperty, "LeadCard");

        // What there is to choose from.
        var offers = new StackPanel();
        offers.Children.Add(SmallHeading("PICK FROM", new Thickness(2, 0, 0, 10)));
        foreach (var group in PickGroups()) offers.Children.Add(group);
        if (day.Offered.Count == 0)
            offers.Children.Add(Words("No open tasks, and no video has a next step. Type what you want to do.", 13, "MutedTextBrush", margin: new Thickness(2, 0, 0, 12)));
        var more = SaidBox("Add something else", "Add something else to today", whenEmpty: null);
        more.Margin = new Thickness(0, 4, 0, 16);
        offers.Children.Add(more);

        _morningPlanSide = card;
        _morningOfferSide = offers;
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(card);
        grid.Children.Add(offers);
        MorningHost.Children.Add(grid);
        _morningRows = list;
    }

    private FrameworkElement? _morningPlanSide, _morningOfferSide;
    private StackPanel? _morningRows;

    // Side by side where there's room; on an upright monitor the choices go under the day.
    private void FitMorning()
    {
        if (_day is not { Planning: true } || _morningPlanSide == null || _morningOfferSide == null) return;
        var beside = MorningPanel.ActualWidth >= PlanBesideAt;
        Place(_morningPlanSide, row: 0, column: 0, span: beside ? 1 : 3);
        Place(_morningOfferSide, row: beside ? 0 : 1, column: beside ? 2 : 0, span: beside ? 1 : 3);
        _morningPlanSide.VerticalAlignment = VerticalAlignment.Top;
        _morningOfferSide.Margin = new Thickness(0, beside ? 6 : 26, 0, 0);
    }

    // The day falls into place, one thing after another.
    private void Arrive()
    {
        if (_morningRows == null || !SystemParameters.ClientAreaAnimation) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var i = 0; i < _morningRows.Children.Count; i++)
        {
            var row = (FrameworkElement)_morningRows.Children[i];
            var shift = new TranslateTransform();
            row.RenderTransform = shift;
            var wait = TimeSpan.FromMilliseconds(120 + 55 * Math.Min(i, 10));
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = wait, EasingFunction = ease });
            row.Opacity = 0;
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = wait, EasingFunction = ease });
        }
    }

    private Grid RowGrid(DateTime at, Brush? color, string title, string? under, bool fixedThing)
    {
        var grid = new Grid { Margin = new Thickness(0) };
        foreach (var width in new[] { new GridLength(76), new GridLength(18), new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var time = Words(Clock(at), 13, fixedThing ? "MutedTextBrush" : "AccentBrush", strong: !fixedThing, margin: new Thickness(0, 1, 0, 0));
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 7, 0, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        if (color != null) dot.Fill = color;
        else Themed(dot, Shape.FillProperty, "HazardBrush");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Words(title, 15, fixedThing ? "MutedTextBrush" : "TextBrush"));
        if (!string.IsNullOrEmpty(under)) words.Children.Add(Words(under, 12, "MutedTextBrush", margin: new Thickness(0, 1, 0, 0)));
        Grid.SetColumn(dot, 1);
        Grid.SetColumn(words, 2);
        foreach (var part in new UIElement[] { time, dot, words }) grid.Children.Add(part);
        return grid;
    }

    private static Border RowFace(Grid content, FrameworkElement? controls)
    {
        var face = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 8, 6, 8), Background = Brushes.Transparent, Child = content };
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
        button.Padding = new Thickness(7, 3, 7, 3);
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
            return RowFace(row, day.Said.Contains(ev) ? Small("✕", "Take out " + title, "Take it out", () => { day.Said.Remove(ev); DrawMorning(); }) : null);
        }

        var at = day.Plan.IndexOf(pick);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        controls.Children.Add(Small("−", "Shorter: " + pick.Text, "15 minutes less", () => { pick.Minutes -= 15; DrawMorning(); }, pick.Minutes > 15));
        var time = Words(DurationText.Format(pick.Minutes), 12.5, margin: new Thickness(1, 0, 1, 0));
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
        controls.Children.Add(Small("✕", "Take out " + pick.Text, "Not today", () => { day.Plan.Remove(pick); DrawMorning(); }));
        return RowFace(RowGrid(slot.Start, HexBrush(PickColor(pick)), pick.Text, string.Join("  ·  ", new[] { pick.Project?.Name ?? (pick.Typed ? null : PickGroup(pick)), pick.Why }.Where(t => !string.IsNullOrEmpty(t))), fixedThing: false), controls);
    }

    private Border DueRow(DailyGoal goal) => RowFace(RowGrid(goal.DueAt!.Value, null, goal.Text, "Due then", fixedThing: true), null);

    private string PickColor(Pick pick) => pick.Project?.ChannelColor ?? (pick.Task != null ? BlockColor(pick.Task) : EventPalette.Colors[0]);

    private static string PickGroup(Pick pick) => pick.Task == null ? "Added today" : pick.Task.ProjectName is { Length: > 0 } list ? list : GroupLabel(GoogleGoalsSync.GroupOf(pick.Task));

    private const string AllVideos = "\n"; // no video is called that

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
            more.Margin = new Thickness(6, -2, 0, 10);
            yield return more;
        }
        foreach (var list in day.Offered.Where(p => p.Project == null && !p.Typed).GroupBy(PickGroup))
            yield return PickGroupCard(list.Key, null, null, list.ToList());
    }

    private Border PickGroupCard(string name, string? color, string? detail, List<Pick> picks)
    {
        var day = _day!;
        var head = new DockPanel { Margin = new Thickness(2, 0, 2, 6) };
        if (HexBrush(color) is { } brush)
        {
            var dot = new Ellipse { Width = 9, Height = 9, Fill = brush, Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dot, Dock.Left);
            head.Children.Add(dot);
        }
        if (!string.IsNullOrEmpty(detail))
        {
            var right = Words(detail, 11.5, "MutedTextBrush", margin: new Thickness(10, 0, 0, 0));
            right.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(right, Dock.Right);
            head.Children.Add(right);
        }
        head.Children.Add(Words(name, 14, strong: true));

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
        var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(12, 11, 12, 8), Margin = new Thickness(0, 0, 0, 10), Child = body };
        Themed(card, Border.BackgroundProperty, "CardBrush");
        Themed(card, Border.BorderBrushProperty, "BorderBrush");
        Themed(card, Border.CornerRadiusProperty, "CornerRadiusBase");
        return card;
    }

    private CheckBox PickRow(Pick pick)
    {
        var day = _day!;
        var words = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
        words.Children.Add(Words(pick.Text, 13.5));
        if (pick.Why != null && !pick.Typed) words.Children.Add(Words(pick.Why, 11.5, pick.Late ? "DangerBrush" : "MutedTextBrush"));
        var box = new CheckBox { Content = words, IsChecked = day.Plan.Contains(pick), Margin = new Thickness(2, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(box, "Today: " + pick.Text);
        box.Click += (_, _) =>
        {
            if (!day.Plan.Remove(pick)) day.Plan.Add(pick);
            DrawMorning();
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
