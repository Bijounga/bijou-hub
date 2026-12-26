using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Views;

// A project: what's set about it at the top, and its steps (see StepsList). It works on a copy, which Save puts back.
public partial class ProjectEditorWindow : Window
{
    private static bool _hideDone; // the same for the next one opened
    private readonly Project _working;
    private readonly bool _ready;
    private bool _changed, _leaving;
    private DateTime? _due;
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(12) };

    public Project Project { get; }

    public ProjectEditorWindow(Project project, List<WorkMode> modes)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Project = project;
        _working = project.Clone();
        MaxHeight = SystemParameters.WorkArea.Height;

        // A new one has a stand-in for a name; it's there to be typed over.
        var fresh = _working.Name == new Project().Name;
        NameBox.Text = fresh ? "" : _working.Name;
        Title = fresh ? "New project" : "Edit project";
        BudgetBox.Text = _working.DefaultTargetMinutes?.ToString() ?? "";

        ModeCombo.Items.Add(new WorkMode { Id = "", Name = "(no mode)" });
        foreach (var mode in modes) ModeCombo.Items.Add(mode);
        ModeCombo.SelectedItem = ModeCombo.Items.Cast<WorkMode>().FirstOrDefault(m => m.Id == (_working.LinkedModeId ?? "")) ?? ModeCombo.Items[0];

        FillChannels(_working.ChannelId);
        MainBox.IsChecked = _working.IsMain;

        _due = DueText.Day(_working.DueDate);
        ShowDue();
        DuePickerControl.Picked += (date, _) =>
        {
            _due = date;
            _changed = true;
            ShowDue();
            DuePopup.IsOpen = false; // a day is all there is to pick
        };

        Steps.Load(_working.Goals, _hideDone);
        Steps.Changed += () =>
        {
            _changed = true;
            ShowProgress();
        };
        Steps.Removed += what =>
        {
            UndoText.Text = "Removed " + what;
            UndoRow.Visibility = Visibility.Visible;
            _undoTimer.Stop();
            _undoTimer.Start();
        };
        _undoTimer.Tick += (_, _) => HideUndo();
        Closed += (_, _) => _undoTimer.Stop();

        ShowMore();
        ShowProgress();
        _ready = true;
        if (fresh) Loaded += (_, _) => NameBox.Focus();
    }

    // ---------- At the top ----------

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _changed = true;
        ShowMore();
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        NameHint.Visibility = NameBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ThemeHint("FaintTextBrush");
        if (_ready) _changed = true;
    }

    private void ThemeHint(string brush) => NameHint.SetResourceReference(TextBlock.ForegroundProperty, brush);

    private void NameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        NameBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); // a name is one line
        e.Handled = true;
    }

    private void ShowDue()
    {
        DueButtonText.Text = _due is DateTime day ? "Due " + day.ToString(day.Year == DateTime.Today.Year ? "ddd, MMM d" : "ddd, MMM d, yyyy", CultureInfo.CurrentCulture) : "Due date";
        ClearDueButton.Visibility = _due != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Due_Click(object sender, RoutedEventArgs e)
    {
        DuePickerControl.Load(_due, null);
        DuePopup.IsOpen = true;
    }

    private void ClearDue_Click(object sender, RoutedEventArgs e)
    {
        _due = null;
        _changed = true;
        ShowDue();
    }

    private int? Budget => int.TryParse(BudgetBox.Text.Trim(), out var minutes) && minutes > 0 ? minutes : null;

    // Folded away, and saying what's set.
    private void ShowMore()
    {
        var open = MorePanel.Visibility == Visibility.Visible;
        var set = new[] { ModeCombo.SelectedItem is WorkMode { Id: not "" } mode ? mode.Name : null, Budget is int minutes ? DurationText.Format(minutes) : null }.OfType<string>().ToList();
        MoreText.Text = open || set.Count == 0 ? "Session settings" : "Session: " + string.Join(", ", set);
        MoreChevron.Text = open ? "\uE70E" : "\uE70D";
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MorePanel.Visibility = MorePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ShowMore();
    }

    // "(no channel)" plus every channel, each with its color dot; keeps the chosen one across an edit of them.
    private void FillChannels(string? selectedId)
    {
        ChannelCombo.Items.Clear();
        ChannelCombo.Items.Add(new Channel { Id = "", Name = "(no channel)", Color = "Transparent" });
        foreach (var channel in new ChannelStore().Load()) ChannelCombo.Items.Add(channel);
        ChannelCombo.SelectedItem = ChannelCombo.Items.Cast<Channel>().FirstOrDefault(c => c.Id == (selectedId ?? "")) ?? ChannelCombo.Items[0];
    }

    private void ManageChannels_Click(object sender, RoutedEventArgs e)
    {
        var current = (ChannelCombo.SelectedItem as Channel)?.Id;
        if (new ChannelsWindow(new ChannelStore().Load(), addOne: ChannelCombo.Items.Count == 1) { Owner = this }.ShowDialog() == true)
            FillChannels(current);
    }

    // ---------- The steps ----------

    private void ShowProgress()
    {
        var (done, total) = Steps.Progress();
        var share = total == 0 ? 0 : Math.Clamp(Steps.Completion, 0, 1);
        ProgressText.Text = total == 0 ? "" : $"{done} of {total} done  ·  {Math.Round(share * 100)}%";
        ProgressTrack.Visibility = total == 0 ? Visibility.Hidden : Visibility.Visible;
        FillTo(share, _ready);

        HideDoneButton.Visibility = done > 0 || Steps.HideDone ? Visibility.Visible : Visibility.Collapsed;
        HideDoneText.Text = Steps.HideDone ? $"Show {done} done" : "Hide done";
        var folded = Steps.AllFolded;
        FoldButton.Visibility = Steps.HasParts ? Visibility.Visible : Visibility.Collapsed;
        FoldGlyph.Text = folded ? "\uE70D" : "\uE70E";
        FoldButton.ToolTip = folded ? "Open every section" : "Fold every section";
        System.Windows.Automation.AutomationProperties.SetName(FoldButton, (string)FoldButton.ToolTip);
    }

    private void FillTo(double share, bool slide)
    {
        var width = Math.Max(0, ProgressTrack.ActualWidth * share);
        ProgressFill.BeginAnimation(WidthProperty, slide && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(width, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } } : null);
        ProgressFill.Width = width;
    }

    private void ProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e) => FillTo(Steps.Progress().Total == 0 ? 0 : Math.Clamp(Steps.Completion, 0, 1), slide: false);

    private void HideDone_Click(object sender, RoutedEventArgs e)
    {
        Steps.HideDone = _hideDone = !Steps.HideDone;
        ShowProgress();
    }

    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        Steps.FoldAll(!Steps.AllFolded);
        ShowProgress();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        HideUndo();
        Steps.Undo();
    }

    private void HideUndo()
    {
        _undoTimer.Stop();
        UndoRow.Visibility = Visibility.Hidden;
    }

    // ---------- Done ----------

    // Not a preview: a box being typed in gets its own Ctrl+Z and Escape first.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) Save();
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && UndoRow.Visibility == Visibility.Visible) Undo_Click(this, e);
        else if (e.Key == Key.Escape && LeaveRow.Visibility == Visibility.Visible) Asking(false);
        else if (e.Key == Key.Escape) Close();
        else return;
        e.Handled = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            Asking(false);
            NameBox.Text = "";
            ThemeHint("DangerBrush");
            NameBox.Focus();
            return;
        }

        Steps.Finish();
        Project.Name = name;
        Project.LinkedModeId = ModeCombo.SelectedItem is WorkMode { Id: not "" } mode ? mode.Id : null;
        Project.ChannelId = ChannelCombo.SelectedItem is Channel { Id: not "" } channel ? channel.Id : null;
        Project.IsMain = MainBox.IsChecked == true;
        Project.DefaultTargetMinutes = Budget;
        Project.DueDate = _due is DateTime due ? DueText.Key(due) : null;
        Project.Goals.Clear();
        foreach (var goal in _working.Goals) Project.Goals.Add(goal);

        _leaving = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        _leaving = true;
        Close();
    }

    private void KeepEditing_Click(object sender, RoutedEventArgs e) => Asking(false);

    private void Asking(bool ask)
    {
        LeaveRow.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
        FooterRow.Visibility = ask ? Visibility.Hidden : Visibility.Visible;
        if (ask) LeaveSaveButton.Focus();
    }

    // However it's closed, changes aren't dropped without asking.
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_leaving || !_changed || e.Cancel) return;
        e.Cancel = true;
        Asking(true);
    }
}
