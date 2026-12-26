using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub;

// Beside the list on the Tasks page: everything about the task that's picked, each thing on its own line
// with what it means, so nothing about a task is only in a menu. A window without the room for it has the
// ⋯ on each row instead.
public partial class MainWindow
{
    private const double TaskDetailsAt = 1080;

    private DailyGoal? _picked, _drawn; // the task picked in the list, and the one in the pane

    private void InitTaskDetails()
    {
        TasksOpenList.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject at && ItemsControl.ContainerFromElement(TasksOpenList, at) is ListBoxItem { DataContext: DailyGoal goal }) Pick(goal);
        };
        TasksOpenList.IsKeyboardFocusWithinChanged += (_, _) => PickFocused();
        TasksOpenList.PreviewGotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(PickFocused, DispatcherPriority.Input);
    }

    private void PickFocused()
    {
        if (TasksOpenList.IsKeyboardFocusWithin && Keyboard.FocusedElement is FrameworkElement { DataContext: DailyGoal goal }) Pick(goal);
    }

    private void Pick(DailyGoal goal)
    {
        if (_picked == goal) return;
        _picked = goal;
        DrawTaskDetails(arriving: true);
    }

    private void DrawTaskDetails(bool arriving = false)
    {
        var room = TasksPanel.IsVisible && TasksPanel.ActualWidth >= TaskDetailsAt;
        var goals = TasksOpenList.Items.OfType<DailyGoal>().ToList();
        if (_picked == null || !goals.Contains(_picked)) _picked = goals.FirstOrDefault(g => !g.Done);
        TaskDetails.Visibility = room && _picked != null ? Visibility.Visible : Visibility.Collapsed;
        TasksOpenList.SelectedItem = room ? _picked : null;
        if (!room || _picked is not { } goal) return;
        if (_drawn == goal && TaskDetails.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox) return; // being renamed
        _drawn = goal;

        var now = DateTime.Now;
        var body = new StackPanel();
        var title = new TextBox { Text = goal.Text, FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(-2, 0, 0, 14) };
        Themed(title, StyleProperty, "BareNotes");
        Themed(title, FontFamilyProperty, "HeadingFont");
        AutomationProperties.SetName(title, "Task name");
        void Rename()
        {
            if (title.Text.Trim() is { Length: > 0 } text) goal.Text = text;
            else title.Text = goal.Text;
        }
        title.LostKeyboardFocus += (_, _) => Rename();
        title.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            if (e.Key == Key.Escape) title.Text = goal.Text;
            e.Handled = true;
            TasksInput.Focus();
        };
        body.Children.Add(title);

        var start = Accent("Start", "Start working on it", () => _ = StartOn(goal, null, null));
        start.Padding = new Thickness(16, 11, 16, 11);
        var play = new TextBlock { Text = "\uE768", FontSize = 14, Margin = new Thickness(0, 1, 10, 0) };
        Themed(play, StyleProperty, "IconGlyph");
        var word = new TextBlock { Text = "Start", FontSize = 16, FontWeight = FontWeights.SemiBold };
        foreach (var part in new[] { play, word }) part.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = start });
        start.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { play, word } };
        body.Children.Add(start);
        if (ModeFor(goal, null) is { } mode)
        {
            var how = Words($"{mode.Name}, no time limit", 13, "MutedTextBrush", margin: new Thickness(0, 6, 0, 0));
            how.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(how);
        }
        body.Children.Add(new Border { Height = 14 });

        var on = OnMyDay(goal);
        body.Children.Add(DetailRow("\uE706", on ? "On My Day" : "Add to My Day", on ? "Click to take it off" : "Work on it today", on, () => TurnMyDay(goal)));
        body.Children.Add(DetailRow(goal.Starred ? "\uE735" : "\uE734", goal.Starred ? "Starred" : "Star", goal.Starred ? "Stays at the top" : "Pin it to the top", goal.Starred, () => { goal.Starred = !goal.Starred; DrawTaskDetails(); }));

        // When it has to be done by. Not the same as when it's worked on, so it says so.
        var due = DueText.Day(goal.Due);
        var (chip, late) = DueText.Chip(goal, DateTime.MinValue, now);
        body.Children.Add(DetailRow("\uE787", due == null ? "Set a deadline" : late ? $"Was due {chip}" : $"Due {chip}", due == null ? "The day it has to be done by" : null, due != null, () => OpenDuePicker(TaskDetails, goal), late));
        var days = new WrapPanel { Margin = new Thickness(40, 0, 0, 8) };
        var monday = DateTime.Today.AddDays(((int)DayOfWeek.Monday - (int)DateTime.Today.DayOfWeek + 7) % 7 is var ahead && ahead == 0 ? 7 : ahead);
        foreach (var (name, day) in new (string, DateTime?)[] { ("Today", DateTime.Today), ("Tomorrow", DateTime.Today.AddDays(1)), ("Next week", monday), ("None", null) })
        {
            if (day == null && due == null) continue;
            var pick = Quiet(name, day == null ? "Remove the deadline" : "Due " + name.ToLowerInvariant(), () => SetDue(goal, day), day != null && day == due ? "AccentBrush" : "MutedTextBrush");
            pick.Padding = new Thickness(9, 5, 9, 5);
            days.Children.Add(pick);
        }
        body.Children.Add(days);

        var block = _events.Where(e => e.TaskKey == goal.StableKey && e.End > now).MinBy(e => e.Start);
        body.Children.Add(DetailRow("\uE823", block == null ? "Schedule an hour today" : $"{DueText.DayLabel(block.Start, DateTime.Today)}, {Clock(block.Start)} to {Clock(block.End)}",
            block == null ? "In the next free time on your calendar" : "Open it on the calendar", block != null, () =>
            {
                if (block == null) BlockOut(goal, DateTime.Today);
                else ShowCalendar(block.Start.Date, CalendarMode.Day);
                DrawTaskDetails();
            }));
        Button? project = null;
        body.Children.Add(project = DetailRow("\uE8B7", goal.ChipText is { Length: > 0 } list ? list : "No project", goal.HasProject ? "Change where it belongs" : "Link it to a project", goal.HasProject, () => ShowProjectPicker(goal, project!)));
        body.Children.Add(DetailRow("\uE916", goal.PaceText is { Length: > 0 } pace ? pace : "Set a pace", "Time for it every day or week", goal.HasPace, () => SetPace(goal)));

        body.Children.Add(new Border { Height = 8 });
        body.Children.Add(DetailRow("\uE74D", "Delete", null, false, () => DeleteGoal(goal)));
        TaskDetails.Content = body;
        if (arriving) Motion.Rise(body, 8, Motion.Short);
    }

    private static Button DetailRow(string glyph, string what, string? under, bool lit, Action click, bool late = false)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 18, Width = 34, VerticalAlignment = VerticalAlignment.Center };
        Themed(icon, StyleProperty, "IconGlyph");
        Themed(icon, TextBlock.ForegroundProperty, late ? "DangerBrush" : lit ? "AccentBrush" : "MutedTextBrush");
        DockPanel.SetDock(icon, Dock.Left);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Words(what, 15, late ? "DangerBrush" : "TextBrush") } };
        if (under != null) words.Children.Add(Words(under, 13, "MutedTextBrush"));
        var row = new Button { Content = new DockPanel { Children = { icon, words } }, MinHeight = 46, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Themed(row, StyleProperty, "RowButton");
        AutomationProperties.SetName(row, what);
        row.Click += (_, _) =>
        {
            if (Keyboard.FocusedElement is TextBox) Keyboard.ClearFocus(); // a new name counts first
            click();
        };
        return row;
    }

    private void SetDue(DailyGoal goal, DateTime? day)
    {
        _dueTarget = goal;
        DuePicker_Picked(day, day == null ? null : DueText.Time(goal.DueTime));
        _dueTarget = null;
        DrawTaskDetails();
    }
}
