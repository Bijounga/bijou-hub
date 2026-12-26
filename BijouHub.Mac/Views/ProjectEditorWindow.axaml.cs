using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Mac.Views;

public partial class ProjectEditorWindow : Window
{
    public static readonly IValueConverter IsZeroConverter =
        new FuncValueConverter<int, bool>(count => count == 0);
    public static readonly IValueConverter IsNotZeroConverter =
        new FuncValueConverter<int, bool>(count => count != 0);

    private readonly Project _project;
    private readonly ObservableCollection<Goal> _goals; // a copy, which Save puts back

    public ProjectEditorWindow() : this(new Project()) { }

    public ProjectEditorWindow(Project project)
    {
        InitializeComponent();
        _project = project;

        NameBox.Text = project.Name;
        BudgetBox.Text = project.DefaultTargetMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        GoalsList.ItemsSource = _goals = project.Clone().Goals;
        FillChannels(project.ChannelId);
        MainBox.IsChecked = project.IsMain;

        _due = DueText.Day(project.DueDate);
        ShowDue();
        _duePicker = new DuePicker { ShowTime = false };
        _dueFlyout = new Flyout { Content = _duePicker, Placement = PlacementMode.BottomEdgeAlignedLeft };
        _dueFlyout.FlyoutPresenterClasses.Add("bare");
        _duePicker.Picked += (date, _) =>
        {
            _due = date;
            ShowDue();
            _dueFlyout.Hide(); // a day is all there is to pick
        };
    }

    private DateTime? _due;
    private readonly DuePicker _duePicker;
    private readonly Flyout _dueFlyout;

    private void ShowDue()
    {
        DueButtonText.Text = _due is DateTime day ? day.ToString("ddd, MMM d, yyyy", CultureInfo.CurrentCulture) : "Set a date";
        ClearDueButton.IsVisible = _due != null;
    }

    private void Due_Click(object? sender, RoutedEventArgs e)
    {
        _duePicker.Load(_due, null);
        _dueFlyout.ShowAt(DueButton);
    }

    private void ClearDue_Click(object? sender, RoutedEventArgs e)
    {
        _due = null;
        ShowDue();
    }

    // "(none)" plus every channel, each with its color dot; keeps the chosen one across a Manage.
    private void FillChannels(string? selectedId)
    {
        var items = new List<Channel> { new() { Id = "", Name = "(none)", Color = "#00000000" } };
        items.AddRange(new ChannelStore().Load());
        ChannelCombo.ItemsSource = items;
        ChannelCombo.SelectedItem = items.FirstOrDefault(c => c.Id == (selectedId ?? "")) ?? items[0];
    }

    private async void ManageChannels_Click(object? sender, RoutedEventArgs e)
    {
        var current = (ChannelCombo.SelectedItem as Channel)?.Id;
        var count = (ChannelCombo.ItemsSource as List<Channel>)?.Count ?? 1;
        if (await new ChannelsWindow(new ChannelStore().Load(), addOne: count == 1).ShowDialog<bool>(this))
            FillChannels(current);
    }

    private void AddBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        TakeAdded(sender as TextBox);
        e.Handled = true;
    }

    // What was typed counts, entered or not.
    private void AddBox_LostFocus(object? sender, RoutedEventArgs e) => TakeAdded(sender as TextBox);

    private void TakeAdded(TextBox? box)
    {
        if (box == null || StepEdits.Lines(box.Text) is not { Count: > 0 } names) return;
        box.Text = "";
        var into = (box.Tag as Goal)?.SubGoals ?? _goals;
        foreach (var name in names) StepEdits.Add(into, name);
        box.BringIntoView();
    }

    private void RemoveGoal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Goal goal })
            StepEdits.Remove(_goals, goal);
    }

    private void AddSubGoal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Goal goal })
            StepEdits.Add(goal.SubGoals, "New step");
    }

    private void RemoveSubGoal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Goal subGoal }) return;
        foreach (var goal in _goals) StepEdits.Remove(goal.SubGoals, subGoal);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox typing && (typing == AddGoalBox || typing.Tag is Goal)) TakeAdded(typing);
        StepEdits.Tidy(_goals);
        _project.Goals.Clear();
        foreach (var goal in _goals) _project.Goals.Add(goal);

        var name = NameBox.Text?.Trim();
        if (!string.IsNullOrEmpty(name))
            _project.Name = name;

        _project.DefaultTargetMinutes = int.TryParse(BudgetBox.Text, out var minutes) ? minutes : null;
        _project.ChannelId = ChannelCombo.SelectedItem is Channel { Id: not "" } channel ? channel.Id : null;
        _project.IsMain = MainBox.IsChecked == true;
        _project.DueDate = _due is DateTime due ? DueText.Key(due) : null;

        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
