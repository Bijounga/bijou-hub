using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;
using BijouHub.Views;

namespace BijouHub;

public partial class MainWindow : Window
{
    // BIJOUHUB_IDLE_MINUTES lets automated tests run without someone at the keyboard.
    private static readonly TimeSpan IdleThreshold = TimeSpan.FromMinutes(
        double.TryParse(Environment.GetEnvironmentVariable("BIJOUHUB_IDLE_MINUTES"), out var idleMinutes) ? idleMinutes : 3);
    private static readonly TimeSpan BlockReminderInterval = TimeSpan.FromSeconds(20);

    private readonly ModeStore _modeStore = new();
    private readonly ProjectStore _projectStore = new();
    private readonly SessionLogService _logService = new();
    private readonly BlockWatcher _blockWatcher = new();
    private readonly KeybindStore _keybindStore = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly QuickLaunchStore _quickLaunchStore = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _blockReminderTimer;
    private readonly Dictionary<string, DockPanel> _pendingBlockRows = new();
    private readonly Dictionary<string, BlockAlertWindow> _pendingAlertWindows = new();
    private List<WorkMode> _modes = new();
    private List<Project> _projects = new();
    private List<QuickLaunchApp> _quickLaunchApps = new();
    private Project? _detailProject;

    private WorkMode? _activeMode;
    private Project? _activeProject;
    private Goal? _activeGoal;
    private int? _targetMinutes;
    private bool _countDownMode;
    private bool _budgetAlertShown;
    private BudgetAlertWindow? _budgetAlertWindow;
    private DateTime _sessionStart;
    private int _activeSeconds;
    private int _idleSeconds;
    private bool _isIdle;
    private bool _notesVisible = true;
    private TimerPopoutWindow? _timerPopout;
    private bool _paused;
    private bool _sessionStarting;

    // Stream Deck key (the plugin's per-key id) that started the running session, if any —
    // tells the deck which key should draw the live countdown.
    private string? _deckKeyId;
    private readonly StreamDeckBridge _deckBridge;

    private bool IsSessionActive => _activeMode != null || _activeProject != null;

    public MainWindow()
    {
        InitializeComponent();

        // A video's notes save a moment after typing stops, not only on leaving the page: a crash or a
        // power cut once took a whole night's notes that were still only on screen.
        _projectNotesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _projectNotesTimer.Tick += (_, _) =>
        {
            _projectNotesTimer.Stop();
            if (_detailProject != null && NotesPanel.Visibility == Visibility.Visible) SaveFreeformNotes();
        };
        NotesRichBox.TextChanged += (_, _) =>
        {
            if (_loadingProjectNotes) return;
            _projectNotesTimer.Stop();
            _projectNotesTimer.Start();
        };
        DarkTitleBar.Apply(this);
        RefreshThemeChrome();
        _deckBridge = new StreamDeckBridge(command => Dispatcher.InvokeAsync(command).Task, HandleDeckCommand);
        Closing += (_, e) =>
        {
            // Kept running for the Stream Deck or the widgets: the close button hides it to the tray.
            if ((_keepRunning || AnyWidgetOpen) && !App.Quitting)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (!App.Quitting && _googlePending > 0)
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(QuitApp); // which comes back here once that change is sent; a window can't close itself while it's closing
                return;
            }
            _tray?.Dispose();

            if (NotesPanel.Visibility == Visibility.Visible) SaveFreeformNotes();
            _shuttingDown = true;
            _timerPopout?.Close();
            _tasksPopout?.Close();
            _timerWidget?.Close();
            _blackout?.Close();
            _deckBridge.Dispose();
            if (_notesSaveTimer?.IsEnabled == true) SaveDailyPlan(); // notes typed in the last second
            _dailyStore.Flush(); // goal saves are written in the background
            var currentSettings = _settingsStore.Load();
            currentSettings.ZoomLevel = AppScaleTransform.ScaleX;
            _settingsStore.Save(currentSettings);

            if (IsSessionActive)
                FinalizeSessionSilently();
            SyncedFile.Flush();
        };
        // With a reminder or an alert still on screen, BijouHub would go on running with no window of its own.
        Closed += (_, _) => Application.Current.Shutdown();

        RecoverInterruptedSessionIfAny();
        DoNotDisturb.Restore(); // left on by a session that didn't end cleanly

        var settings = _settingsStore.Load();
        _dailyTargetMinutes = settings.DailyTargetMinutes;
        _showCompleted = settings.ShowCompletedGoals;
        AppScaleTransform.ScaleX = settings.ZoomLevel;
        AppScaleTransform.ScaleY = settings.ZoomLevel;

        _modes = _modeStore.Load();
        ModesList.ItemsSource = _modes;

        _projects = _projectStore.Load();
        InitChannels();

        _blockWatcher.NewBlockedProcessDetected += OnNewBlockedProcessDetected;
        _blockWatcher.HardBlockedProcessClosed += OnHardBlockedProcessClosed;
        StartSearchWatch();

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += TickTimer_Tick;

        _blockReminderTimer = new DispatcherTimer { Interval = BlockReminderInterval };
        _blockReminderTimer.Tick += (_, _) =>
        {
            if (_pendingBlockRows.Count > 0)
                System.Media.SystemSounds.Exclamation.Play();
        };

        _deckBridge.Start();

        _quickLaunchApps = _quickLaunchStore.Load();
        InitCalendar();
        InitNotesToolbar();
        InitDailyGoals();
        InitDue();
        InitLogWatch();
        InitPaces();
        InitHomeLayout();
        InitSessionTask();
        InitTasksPage();
        InitGoogleTasks();
        InitGoalScopes();
        InitHomeFolds();
        VersionText.Text = "v" + AppVersion;
        RefreshQuickLaunchPanel();
        UpdateSyncFolderButtonLabel();
        UpdateStartupButtonLabel();
        InitTray();
        ShowHome();
        _ = CheckForUpdateAsync();
        // Kept running in the tray, BijouHub can go days without a restart: look again every few hours.
        var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        updateTimer.Tick += (_, _) => { if (_pendingUpdate == null) _ = CheckForUpdateAsync(); };
        updateTimer.Start();
    }

    // "1.13.0" — the informational version minus the commit hash the SDK appends.
    private static string AppVersion =>
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "")
        .Split('+')[0];

    private UpdateInfo? _pendingUpdate;

    private async Task<UpdateInfo?> CheckForUpdateAsync()
    {
        var update = await UpdateService.CheckForUpdateAsync();
        if (update == null) return null;

        _pendingUpdate = update;
        if (!IsVisible) _tray?.ShowBalloon("BijouHub update", $"Version {update.Version} is ready. Open BijouHub and click Update.");
        UpdateButton.Content = $"⬆ Update to v{update.Version}";
        UpdateButton.ToolTip = "A new version of BijouHub is available. Click to download and restart.";
        UpdateButton.Visibility = Visibility.Visible;
        return update;
    }

    private bool _checkingForUpdates;

    // Clicking the version number checks for an update right now.
    private async void VersionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingForUpdates) return;
        _checkingForUpdates = true;
        VersionText.Text = "checking…";
        var update = await CheckForUpdateAsync();
        VersionText.Text = update != null ? "update ready ↓" : "up to date ✓";
        await Task.Delay(2500);
        VersionText.Text = "v" + AppVersion;
        _checkingForUpdates = false;
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;

        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Downloading…";
        try
        {
            var progress = new Progress<int>(percent => UpdateButton.Content = percent < 100 ? $"Downloading {percent}%" : "Restarting…");
            await UpdateService.DownloadAndApplyAsync(_pendingUpdate.DownloadUrl, progress);
        }
        catch (Exception ex)
        {
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = $"⬆ Update to v{_pendingUpdate.Version}";
            MessageBox.Show($"Couldn't apply the update: {ex.Message}", "Update Failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SetupAnimatedProgressFill()
    {
        var stripes = new System.Windows.Media.GeometryDrawing
        {
            Brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)Application.Current.Resources["HazardColor"]),
            Geometry = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 10, 10))
        };
        var hatch = new System.Windows.Media.GeometryDrawing
        {
            Brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0, 0, 0)),
            Geometry = System.Windows.Media.Geometry.Parse("M0,10 L10,0 L10,3 L3,10 Z M0,3 L3,0 L0,0 Z")
        };
        var group = new System.Windows.Media.DrawingGroup();
        group.Children.Add(stripes);
        group.Children.Add(hatch);

        var scroll = new System.Windows.Media.TranslateTransform();
        var brush = new System.Windows.Media.DrawingBrush(group)
        {
            TileMode = System.Windows.Media.TileMode.Tile,
            Viewport = new Rect(0, 0, 10, 10),
            ViewportUnits = System.Windows.Media.BrushMappingMode.Absolute,
            Stretch = System.Windows.Media.Stretch.None,
            Transform = scroll
        };

        ProjectProgressFill.Background = brush;

        var anim = new DoubleAnimation(0, 10, TimeSpan.FromSeconds(0.8)) { RepeatBehavior = RepeatBehavior.Forever };
        scroll.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
    }

    private static readonly int[] NoteFontSizes = { 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 32, 40, 48 };

    private void InitNotesToolbar()
    {
        foreach (var size in NoteFontSizes)
            NotesFontSizeCombo.Items.Add(size);
        NotesFontSizeCombo.SelectedItem = 14;

        // Reading every font on the computer is slow, so that waits until the list is opened.
        NotesFontFamilyCombo.Items.Add("Consolas");
        NotesFontFamilyCombo.SelectedIndex = 0;
        NotesFontFamilyCombo.DropDownOpened += FillNotesFonts;
    }

    private void FillNotesFonts(object? sender, EventArgs e)
    {
        NotesFontFamilyCombo.DropDownOpened -= FillNotesFonts;
        var fonts = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Where(f => f != "Consolas")
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        // Around the one that's there, which stays the picked one.
        var before = fonts.Count(f => StringComparer.OrdinalIgnoreCase.Compare(f, "Consolas") < 0);
        for (var i = 0; i < fonts.Count; i++)
            if (i < before) NotesFontFamilyCombo.Items.Insert(i, fonts[i]);
            else NotesFontFamilyCombo.Items.Add(fonts[i]);
    }

    private void NotesFontSizeUp_Click(object sender, RoutedEventArgs e) => StepFontSize(1);
    private void NotesFontSizeDown_Click(object sender, RoutedEventArgs e) => StepFontSize(-1);

    private void StepFontSize(int direction)
    {
        var current = NotesFontSizeCombo.SelectedItem is int size ? size : 14;
        var index = Array.IndexOf(NoteFontSizes, current);
        var nextIndex = index < 0
            ? Array.FindIndex(NoteFontSizes, s => s >= current)
            : Math.Clamp(index + direction, 0, NoteFontSizes.Length - 1);
        if (nextIndex < 0) nextIndex = direction > 0 ? NoteFontSizes.Length - 1 : 0;

        NotesFontSizeCombo.SelectedItem = NoteFontSizes[nextIndex];
    }

    // ---------- Sidebar / mode list ----------

    private bool _clearingSelection;

    // Nothing picked in the sidebar, for a page of its own (Home, Tasks, Calendar). Quietly: the lists
    // would answer by showing the empty page behind it.
    private void ClearSidebarSelection()
    {
        _clearingSelection = true;
        ModesList.SelectedItem = null;
        ProjectsList.SelectedItem = null;
        _clearingSelection = false;
    }

    private void ModesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_clearingSelection) return;
        if (ModesList.SelectedItem is not WorkMode mode)
        {
            if (!IsSessionActive) ShowEmptyState();
            return;
        }

        ProjectsList.SelectedItem = null;

        if (mode == _activeMode)
        {
            ShowActiveSessionPanel();
            return;
        }

        ShowModeDetail(mode);
    }

    private void NewMode_Click(object sender, RoutedEventArgs e)
    {
        var mode = new WorkMode();
        var editor = new ModeEditorWindow(mode) { Owner = DialogOwner };
        if (editor.ShowDialog() != true) return;

        _modes.Add(mode);
        PersistAndRefreshModeList();
        ModesList.SelectedItem = mode;
    }

    // Right-clicking a mode or project opens it (like a click) and then its Edit / Delete menu.
    private void SidebarList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem item
            && item.DataContext is not ChannelHeader)
            item.IsSelected = true;
    }

    // Only over an item: right-clicking the empty part of the list shows nothing.
    private void SidebarList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement((ListBox)sender, source) is not ListBoxItem item)
        {
            e.Handled = true;
            return;
        }
        if (sender == ProjectsList) BuildProjectMenu(ProjectsList.ContextMenu!, item.DataContext);
    }

    private void EditMode_Click(object sender, RoutedEventArgs e)
    {
        if (ModesList.SelectedItem is not WorkMode mode) return;

        var editor = new ModeEditorWindow(mode) { Owner = DialogOwner };
        if (editor.ShowDialog() != true) return;

        PersistAndRefreshModeList();
        ModesList.SelectedItem = mode;
    }

    private void DeleteMode_Click(object sender, RoutedEventArgs e)
    {
        if (ModesList.SelectedItem is not WorkMode mode) return;

        var confirm = MessageBox.Show($"Delete mode \"{mode.Name}\"?", "Delete Mode",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _modes.Remove(mode);
        PersistAndRefreshModeList();
        ShowEmptyState();
    }

    private void PersistAndRefreshModeList()
    {
        _modeStore.Save(_modes);
        ModesList.ItemsSource = null;
        ModesList.ItemsSource = _modes;
    }

    // ---------- Sidebar / project list ----------

    private void ProjectsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuildingProjectRows || _clearingSelection) return;

        // A channel header isn't a project: keep showing what was open.
        if (ProjectsList.SelectedItem is ChannelHeader)
        {
            _rebuildingProjectRows = true;
            ProjectsList.SelectedItem = _detailProject != null && ProjectsList.Items.Contains(_detailProject) ? _detailProject : null;
            _rebuildingProjectRows = false;
            return;
        }

        if (ProjectsList.SelectedItem is not Project project)
        {
            if (!IsSessionActive) ShowEmptyState();
            return;
        }

        ModesList.SelectedItem = null;

        if (project == _activeProject)
        {
            ShowActiveSessionPanel();
            return;
        }

        ShowProjectDetail(project);
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var project = new Project();
        var editor = new ProjectEditorWindow(project, _modes) { Owner = DialogOwner };
        if (editor.ShowDialog() != true) return;

        _projects.Add(project);
        ChannelRows.SetMain(_projects, project, project.IsMain);
        PersistAndRefreshProjectList();
        ProjectsList.SelectedItem = project;
    }

    private void EditProject_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsList.SelectedItem is not Project project) return;

        var editor = new ProjectEditorWindow(project, _modes) { Owner = DialogOwner };
        if (editor.ShowDialog() != true) return;

        ChannelRows.SetMain(_projects, project, project.IsMain);
        PersistAndRefreshProjectList();
        ProjectsList.SelectedItem = project;
    }

    private void LogTime_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsList.SelectedItem is not Project project) return;

        var dlg = new LogTimeWindow { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;

        var end = DateTime.Now;
        var start = end.AddMinutes(-dlg.TotalMinutes);

        _logService.InsertSession(new SessionRecord
        {
            ModeName = "Manual",
            StartTime = start,
            EndTime = end,
            ActiveSeconds = dlg.TotalMinutes * 60,
            IdleSeconds = 0,
            ProjectId = project.Id,
            ProjectName = project.Name,
            Note = dlg.Note
        });
        InvalidateTodayLogged();
        BroadcastDeckState(); // the deck's total moves with it

        if (!string.IsNullOrEmpty(dlg.Note))
        {
            project.Notes.Add(new ProjectNote { Timestamp = end, Text = dlg.Note });
            _projectStore.Save(_projects);
        }

        SelectProjectAndShowDetail(project);
    }

    private async void DeleteProject_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsList.SelectedItem is not Project project) return;

        // With Google Tasks, the project has a list there too ("EDITING - name"): offer to delete it with it.
        var deleteList = false;
        if (GoogleMode && _googleSync?.HasList(EditingGroup, project.Name) == true)
        {
            var open = _dailyGoals.Count(g => !g.Done && GoogleGoalsSync.GroupOf(g) == EditingGroup
                                              && string.Equals(g.ProjectName, project.Name, StringComparison.OrdinalIgnoreCase));
            var tasks = open switch { 0 => "", 1 => " (1 open task)", _ => $" ({open} open tasks)" };
            var choice = ChoiceWindow.Ask(this, "Delete project",
                $"Delete \"{project.Name}\"?\n\nIt also has a list in Google Tasks, EDITING - {project.Name}{tasks}. " +
                "Delete that too, or keep it (it stays under Editing on the Tasks page and on your phone)?",
                "Delete project only", "Delete project and its list");
            if (choice < 0) return;
            deleteList = choice == 1;
        }
        else
        {
            var confirm = MessageBox.Show($"Delete project \"{project.Name}\"?", "Delete Project",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
        }

        _projects.Remove(project);
        PersistAndRefreshProjectList();
        ShowEmptyState();
        if (deleteList) await DeleteGoogleListAsync(new ListTarget(EditingGroup, project.Name, project.Id, project.Name), askFirst: false);
    }

    private void PersistAndRefreshProjectList()
    {
        _boardBuiltAt = DateTime.MinValue;
        _projectStore.Save(_projects);
        ReloadChannels(); // the project editor can add channels
        RebuildProjectRows();
    }

    private void SelectProjectAndShowDetail(Project project)
    {
        ModesList.SelectedItem = null;
        ProjectsList.SelectedItem = project;
        ShowProjectDetail(project);
    }

    // ---------- Panel switching ----------

    private void HideAllPanels()
    {
        if (NotesPanel.Visibility == Visibility.Visible)
            SaveFreeformNotes();

        Dispatcher.BeginInvoke(SetNavHighlight, DispatcherPriority.Loaded); // whichever page comes up instead
        EmptyState.Visibility = Visibility.Collapsed;
        TasksPanel.Visibility = Visibility.Collapsed;
        CalendarPanel.Visibility = Visibility.Collapsed;
        ModeDetailPanel.Visibility = Visibility.Collapsed;
        ActiveSessionPanel.Visibility = Visibility.Collapsed;
        ProjectDetailPanel.Visibility = Visibility.Collapsed;
        HomePanel.Visibility = Visibility.Collapsed;

        ActiveSessionBanner.Visibility = IsSessionActive ? Visibility.Visible : Visibility.Collapsed;
        if (IsSessionActive)
            ActiveSessionBannerText.Text = TimerDisplay.Text;
    }

    private void UpdateNotesPanelVisibility()
    {
        var show = _notesVisible && _detailProject != null;
        NotesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        var label = _notesVisible ? "Hide notes" : "Show notes";
        if (NotesToggleButton != null) NotesToggleButton.ToolTip = label;
        if (ProjectNotesToggleButton != null) ProjectNotesToggleButton.ToolTip = label;
    }

    private void NotesToggle_Click(object sender, RoutedEventArgs e)
    {
        _notesVisible = !_notesVisible;
        UpdateNotesPanelVisibility();
    }

    private void ActiveSessionBanner_Click(object sender, MouseButtonEventArgs e)
    {
        ShowActiveSessionPanel();
    }

    private void PopoutToggle_Click(object sender, RoutedEventArgs e) => SetTimerPopout(_timerPopout == null);

    // Pops the mini timer out (always on top, for working in another app) or docks it again.
    private void SetTimerPopout(bool open)
    {
        if (!open)
        {
            _timerPopout?.Close();
            return;
        }
        if (_timerPopout != null) return;

        var popout = new TimerPopoutWindow();
        var widgetSpot = WidgetStepsAsideFor(popout);
        popout.UpdateDisplay(_activeProject?.Name ?? _activeMode?.Name ?? "Session", TimerDisplay.Text, ActiveStatus.Text);
        WireSessionTaskPopout(popout);
        popout.DockRequested += () => popout.Close();
        popout.FinishRequested += () =>
        {
            popout.Close();
            FinishSession_Click(this, new RoutedEventArgs());
        };
        popout.FocusScreenRequested += () =>
        {
            if (_blackout == null) ToggleBlackout();
        };
        popout.Closing += (_, _) => _lastPopoutSpot = WidgetPlacement.Position(popout);
        popout.Closed += (_, _) =>
        {
            _timerPopout = null;
            BroadcastDeckState();
            WidgetReturnsAfterPopout();
            SetIconButton(PopoutToggleButton, "\uE8A7", "Pop out the timer");
        };

        _timerPopout = popout;
        SetIconButton(PopoutToggleButton, "\uE73F", "Dock the timer");
        popout.Show();
        if (widgetSpot is { } spot) WidgetPlacement.MoveTo(popout, spot.X, spot.Y);
        BroadcastDeckState();
    }

    private void ShowActiveSessionPanel()
    {
        HideAllPanels();
        ActiveSessionPanel.Visibility = Visibility.Visible;
        FadeIn(ActiveSessionPanel);
        ActiveSessionBanner.Visibility = Visibility.Collapsed;

        _detailProject = _activeProject;
        if (_activeProject != null)
            LoadFreeformNotes(_activeProject);
        UpdateNotesPanelVisibility();
        RefreshSessionTaskPickers();
        RefreshSessionGoals();
    }

    private static void FadeIn(UIElement element)
    {
        element.Opacity = 0;
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    private static readonly Dictionary<TextBlock, DispatcherTimer> Reveals = new();

    // Types the text out. A newer text for the same line takes over from one still being typed.
    private static void TypewriterReveal(TextBlock target, string fullText, int msPerChar = 16, Action? onComplete = null)
    {
        if (Reveals.Remove(target, out var running)) running.Stop();
        target.Text = "";
        if (string.IsNullOrEmpty(fullText))
        {
            onComplete?.Invoke();
            return;
        }

        var i = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(msPerChar) };
        timer.Tick += (_, _) =>
        {
            i++;
            target.Text = fullText[..Math.Min(i, fullText.Length)];
            if (i >= fullText.Length)
            {
                timer.Stop();
                Reveals.Remove(target);
                onComplete?.Invoke();
            }
        };
        Reveals[target] = timer;
        timer.Start();
    }

    private void ShowEmptyState()
    {
        HideAllPanels();
        EmptyState.Visibility = Visibility.Visible;
        FadeIn(EmptyState);

        _detailProject = null;
        UpdateNotesPanelVisibility();
    }

    private void ShowModeDetail(WorkMode mode)
    {
        HideAllPanels();
        ModeDetailPanel.Visibility = Visibility.Visible;
        FadeIn(ModeDetailPanel);

        TypewriterReveal(ModeDetailName, mode.Name);
        ModeDetailLaunchItems.ItemsSource = mode.LaunchItems;
        ModeDetailBlockItems.ItemsSource = mode.BlockItems;
        ModeNoItemsText.Visibility = mode.LaunchItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ModeBlockedLabel.Visibility = ModeDetailBlockItems.Visibility = mode.BlockItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshModeTimers(mode);
        ModeTimerBox.Text = "";
        UpdateModeTimerInput();
        LoadModeMusic(mode);

        _detailProject = null;
        UpdateNotesPanelVisibility();
    }

    private void GoalCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: Goal goal } checkBox) return;

        goal.IsComplete = checkBox.IsChecked ?? false;
        _projectStore.Save(_projects);
        RefreshProjectProgress();
        PopAnimate(checkBox);
    }

    private static void PopAnimate(FrameworkElement element)
    {
        if (element.RenderTransform is not System.Windows.Media.ScaleTransform scale)
        {
            scale = new System.Windows.Media.ScaleTransform(1, 1);
            element.RenderTransform = scale;
            element.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        var pop = new DoubleAnimation(1.3, TimeSpan.FromMilliseconds(160))
        {
            AutoReverse = true,
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }
        };
        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, pop);
    }

    private void RefreshProjectProgress()
    {
        if (_detailProject == null) return;

        var targetWidth = 320 * Math.Clamp(_detailProject.Completion, 0, 1);
        var anim = new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(350))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        ProjectProgressFill.BeginAnimation(FrameworkElement.WidthProperty, anim);

        var next = _detailProject.NextIncompleteGoal();
        var hasGoals = _detailProject.Goals.Count > 0;
        var noteNext = _detailProject.NoteNext();
        ProjectNextCard.Visibility = hasGoals || noteNext != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectNextGoalPart.Visibility = hasGoals ? Visibility.Visible : Visibility.Collapsed;
        ProjectNoteNextPart.Visibility = noteNext != null ? Visibility.Visible : Visibility.Collapsed;
        ProjectNoteNextPart.Margin = new Thickness(0, hasGoals ? 14 : 0, 0, 0);
        if (noteNext is { } found)
        {
            ProjectNoteNextLabel.Text = $"// YOUR NOTE · {found.When:MMM d}";
            ProjectNoteNextText.Text = found.Text;
        }
        ProjectNextText.Text = next?.Name ?? "All goals complete";
        ProjectNextText.SetResourceReference(TextBlock.ForegroundProperty, next == null ? "SuccessBrush" : "TextBrush");
        ProjectProgressLabel.Text = $"{_detailProject.CompletionPercentText} complete";
    }

    private void ShowProjectDetail(Project project)
    {
        HideAllPanels();
        ProjectDetailPanel.Visibility = Visibility.Visible;
        FadeIn(ProjectDetailPanel);
        _detailProject = project;

        TypewriterReveal(ProjectDetailName, project.Name);
        RefreshProjectProgress();

        var totalSeconds = _logService.GetForProject(project.Id).Sum(s => s.ActiveSeconds);
        ProjectTimeSpentText.Text = $"Time spent: {FormatSpan(totalSeconds)}";

        ProjectGoalsDisplay.ItemsSource = project.Goals.Count > 0 ? project.Goals : null;

        ProjectNotesDisplay.ItemsSource = project.Notes.Count > 0
            ? project.Notes.OrderByDescending(n => n.Timestamp)
                .Select(n => $"{n.Timestamp:MMM d, HH:mm} — {n.Text}").ToList()
            : new List<string> { "No notes yet." };

        LoadFreeformNotes(project);
        ApplyNoteKeybinds();
        UpdateNotesPanelVisibility();
    }

    // WPF's RichTextBox XAML serializers (both "Xaml" and "XamlPackage") silently drop
    // InlineUIContainer content, so checklist markers are round-tripped as private-use-area
    // sentinel characters in the text stream instead, and rebuilt into live markers after load.
    private const char UncheckedSentinel = '\uE000';
    private const char CheckedSentinel = '\uE001';

    private System.Windows.Threading.DispatcherTimer _projectNotesTimer = null!;
    private bool _loadingProjectNotes;

    private void LoadFreeformNotes(Project project)
    {
        _projectNotesTimer?.Stop();
        _loadingProjectNotes = true;
        try
        {
            LoadFreeformNotesCore(project);
        }
        finally
        {
            _loadingProjectNotes = false;
        }
    }

    private void LoadFreeformNotesCore(Project project)
    {
        NotesRichBox.Document = new FlowDocument();
        if (string.IsNullOrEmpty(project.FreeformNotesXaml))
        {
            // No rich content saved from Windows yet — if the Mac app wrote plain-text notes,
            // show those instead of an empty box, so notes written on Mac aren't invisible here.
            if (!string.IsNullOrEmpty(project.NotesPlainText))
            {
                foreach (var line in project.NotesPlainText.Split('\n'))
                    NotesRichBox.Document.Blocks.Add(new Paragraph(new Run(line.TrimEnd('\r'))));
            }
            return;
        }

        var range = new TextRange(NotesRichBox.Document.ContentStart, NotesRichBox.Document.ContentEnd);
        try
        {
            using var ms = new MemoryStream(Convert.FromBase64String(project.FreeformNotesXaml));
            range.Load(ms, DataFormats.XamlPackage);
            ReplaceSentinelsWithMarkers();
        }
        catch (FormatException)
        {
            try
            {
                // Legacy format: plain UTF8 XAML text (pre-checklist-marker saves).
                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(project.FreeformNotesXaml));
                range.Load(ms, DataFormats.Xaml);
            }
            catch
            {
                // Corrupt or incompatible saved content; start fresh rather than crash.
            }
        }
        catch
        {
            // Corrupt or incompatible saved content; start fresh rather than crash.
        }

        RefreshNoteColors();
    }

    // Notes never carry a user-chosen text color (the toolbar has no color option), but
    // RichTextBox saves bake the effective foreground into the XAML — so notes saved under
    // a dark theme would load as near-white text under a light one. Strip every foreground
    // back to inherited (the RichTextBox's own theme-driven Foreground), then re-derive the
    // only colored text there is: muted completed checklist lines, plus the marker boxes.
    private void RefreshNoteColors()
    {
        var doc = NotesRichBox.Document;
        doc.ClearValue(FlowDocument.ForegroundProperty);
        ClearForeground(doc.Blocks);

        foreach (var block in doc.Blocks)
        {
            if (block is not Paragraph para) continue;
            foreach (var inline in para.Inlines.ToList())
            {
                if (inline is not InlineUIContainer { Child: Border { Uid: "checklist-marker" } marker } container)
                    continue;
                var isChecked = marker.Child is System.Windows.Shapes.Path;
                ApplyChecklistMarkerVisual(marker, isChecked);
                if (isChecked) StyleChecklistLineFrom(container.ElementEnd, true);
            }
        }
    }

    private static void ClearForeground(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            block.ClearValue(TextElement.ForegroundProperty);
            switch (block)
            {
                case Paragraph p: ClearForeground(p.Inlines); break;
                case Section s: ClearForeground(s.Blocks); break;
                case List l:
                    foreach (var item in l.ListItems) { item.ClearValue(TextElement.ForegroundProperty); ClearForeground(item.Blocks); }
                    break;
            }
        }
    }

    private static void ClearForeground(IEnumerable<Inline> inlines)
    {
        foreach (var inline in inlines)
        {
            inline.ClearValue(TextElement.ForegroundProperty);
            if (inline is Span span) ClearForeground(span.Inlines);
        }
    }

    private void SaveFreeformNotes()
    {
        _projectNotesTimer?.Stop();
        if (_detailProject == null) return;

        var swaps = new List<(Paragraph Para, InlineUIContainer Container, Run Sentinel)>();
        foreach (var block in NotesRichBox.Document.Blocks.ToList())
        {
            if (block is not Paragraph para) continue;
            foreach (var inline in para.Inlines.Cast<Inline>().ToList())
            {
                if (inline is not InlineUIContainer { Child: Border { Uid: "checklist-marker" } border } container)
                    continue;

                var isChecked = border.Child is System.Windows.Shapes.Path;
                var sentinel = new Run((isChecked ? CheckedSentinel : UncheckedSentinel).ToString());
                para.Inlines.InsertBefore(container, sentinel);
                para.Inlines.Remove(container);
                swaps.Add((para, container, sentinel));
            }
        }

        try
        {
            var range = new TextRange(NotesRichBox.Document.ContentStart, NotesRichBox.Document.ContentEnd);
            using var ms = new MemoryStream();
            range.Save(ms, DataFormats.XamlPackage);
            _detailProject.FreeformNotesXaml = Convert.ToBase64String(ms.ToArray());
        }
        finally
        {
            foreach (var (para, container, sentinel) in swaps)
            {
                para.Inlines.InsertBefore(sentinel, container);
                para.Inlines.Remove(sentinel);
            }
        }

        // Mac has no rich text editor, so it reads/writes notes as plain text. Mirror the
        // rich content into that shared field (checklist markers become literal "[ ]"/"[x]")
        // so notes written on Windows are still readable there, and vice versa.
        _detailProject.NotesPlainText = ExtractPlainTextWithChecklist();
        BackUpNotes(_detailProject); // first: this PC's own disk is always there
        _projectStore.Save(_projects);
    }

    // A copy of each video's notes on this PC only, kept apart from the synced file, so another device
    // saving an older projects.json can't take them. One file per video per day, last 14 days kept.
    private static void BackUpNotes(Project project)
    {
        if (string.IsNullOrWhiteSpace(project.NotesPlainText)) return;
        try
        {
            var folder = System.IO.Path.Combine(DataPaths.LocalDir, "note-backups");
            Directory.CreateDirectory(folder);
            var safe = string.Concat(project.Name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            File.WriteAllText(System.IO.Path.Combine(folder, $"{DateTime.Today:yyyy-MM-dd} {safe} {project.Id[..8]}.txt"), project.NotesPlainText);
            foreach (var old in Directory.GetFiles(folder, "*.txt").Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)))
                File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("Couldn't back up notes: " + e.Message);
        }
    }

    private string ExtractPlainTextWithChecklist()
    {
        var lines = new List<string>();
        foreach (var block in NotesRichBox.Document.Blocks)
        {
            if (block is not Paragraph para) continue;
            var sb = new System.Text.StringBuilder();
            foreach (var inline in para.Inlines)
            {
                if (inline is Run run)
                    sb.Append(run.Text);
                else if (inline is InlineUIContainer { Child: Border { Uid: "checklist-marker" } marker })
                    sb.Append(marker.Child is System.Windows.Shapes.Path ? "[x] " : "[ ] ");
            }
            lines.Add(sb.ToString());
        }
        return string.Join(Environment.NewLine, lines);
    }

    private void ReplaceSentinelsWithMarkers()
    {
        foreach (var block in NotesRichBox.Document.Blocks.ToList())
        {
            if (block is not Paragraph para) continue;
            foreach (var inline in para.Inlines.Cast<Inline>().ToList())
            {
                if (inline is not Run run) continue;
                var idx = run.Text.IndexOfAny(new[] { UncheckedSentinel, CheckedSentinel });
                if (idx < 0) continue;

                var isChecked = run.Text[idx] == CheckedSentinel;
                var before = run.Text[..idx];
                var after = run.Text[(idx + 1)..];

                var marker = new InlineUIContainer(CreateChecklistMarker(isChecked));
                para.Inlines.InsertBefore(run, marker);
                if (!string.IsNullOrEmpty(before))
                    para.Inlines.InsertBefore(marker, new Run(before));
                if (!string.IsNullOrEmpty(after))
                    para.Inlines.InsertAfter(marker, new Run(after));
                para.Inlines.Remove(run);
            }
        }
    }

    private void ShowHome()
    {
        HideAllPanels();
        ClearSidebarSelection();
        HomePanel.Visibility = Visibility.Visible;
        _suggestOpen = null;
        _suggestEvery = false;
        ActiveSessionBanner.Visibility = Visibility.Collapsed; // the card at the top has the timer
        FadeIn(HomePanel);
        SetNavHighlight();
        RefreshPastNotes();

        _detailProject = null;
        UpdateNotesPanelVisibility();

        var greeting = Greetings.Random();
        TypewriterReveal(HomeWelcomeText, HomeDate(), msPerChar: 8, onComplete: FitHomeDate);
        TypewriterReveal(HomeGreetingText, greeting, msPerChar: 8);

        // Fresh from the log (another computer may have added time), then kept live by the tick.
        _todayLoggedDay = DateTime.Today;
        _todayLoggedSeconds = _logService.GetTodayTotalSeconds();
        UpdateTodayCard();
        BuildWeekBars(_logService.GetLastNDaysTotals(7));

        RefreshEvents();
        LoadDailyPlan();
        UpdateDailyProgress();
        RefreshDailyProjectCombo();
        _ = RefreshBoardAsync();
        _ = RefreshGoogleGoalsAsync();

        // Opening the app lands here — be ready to type the day's first goal straight away.
        Dispatcher.BeginInvoke(() => DailyGoalInput.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void BuildWeekBars(Dictionary<DateTime, int> days)
    {
        const double barArea = 56;
        var max = Math.Max(1, days.Values.DefaultIfEmpty(0).Max());
        var columns = new List<UIElement>();

        foreach (var (day, seconds) in days.OrderBy(kv => kv.Key))
        {
            var isToday = day == DateTime.Today;
            var bar = new Border
            {
                Width = 14,
                Height = seconds == 0 ? 3 : Math.Max(4, barArea * seconds / max),
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Bottom,
                Opacity = seconds == 0 ? 0.25 : isToday ? 1 : 0.5
            };
            bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");

            var label = new TextBlock
            {
                Text = day.ToString("ddd")[..1],
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 5, 0, 0),
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "TextBrush" : "MutedTextBrush");

            var column = new StackPanel { ToolTip = $"{day:dddd}: {FormatSpan(seconds)}" };
            column.Children.Add(new Grid { Height = barArea, Children = { bar } });
            column.Children.Add(label);
            columns.Add(column);
        }

        HomeWeekBars.ItemsSource = columns;
        HomeWeekText.Text = $"Last 7 days: {FormatSpan(days.Values.Sum())}";
        FoldWeek.Tag = $"{FormatSpan(days.Values.Sum())} worked";
    }

    private void HomeHeader_Click(object sender, MouseButtonEventArgs e) => ShowHome();

    // ---------- Project board (formerly BijouBoard) ----------

    private ProjectBoardService.Board? _board;

    private DateTime _boardBuiltAt;

    // Home is visited often; BijouDocs/BijouMusic don't change that fast. Reuse a board built in
    // the last 30 seconds unless asked (the Refresh button) to re-read.
    private async Task RefreshBoardAsync(bool force = false)
    {
        if (!force && _board != null && DateTime.Now - _boardBuiltAt < TimeSpan.FromSeconds(30))
        {
            ShowBoard();
            return;
        }
        _boardBuiltAt = DateTime.Now;
        var projects = _projects.ToList();
        var sessions = _logService.GetAll();
        _board = await Task.Run(() => ProjectBoardService.Build(projects, sessions));
        ShowBoard();
    }

    // Separate from the refresh so a theme change can re-resolve the tone colors without re-reading files.
    private void ShowBoard()
    {
        if (_board == null) return;

        // Just the chosen channel's projects, summed up on the section's own line.
        var board = _board.Filtered(card => InBoardFilter(card.Project));
        FoldProjects.Tag = string.Join("  ·  ", new[]
        {
            board.Active > 0 ? $"{board.Active} active" : null,
            board.BehindPace > 0 ? $"{board.BehindPace} behind pace" : null,
            board.ReadyToPublish > 0 ? $"{board.ReadyToPublish} ready to publish" : null
        }.OfType<string>());
        if (!FoldProjects.IsExpanded) return; // the cards are built when they're looked at

        BuildChannelPills();
        BoardCards.ItemsSource = null;
        BoardCards.ItemsSource = board.Cards.OrderByDescending(c => c.Project.IsMain).ToList(); // each channel's main project first
        BoardEmptyText.Text = _board.Cards.Count > 0 ? "No projects in this channel yet." : "No projects yet — add one with the + next to Projects.";
        BoardEmptyText.Visibility = board.Cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RefreshBoard_Click(object sender, RoutedEventArgs e) => await RefreshBoardAsync(force: true);

    private void BoardCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProjectBoardService.Card card }) return;
        var project = card.Project;

        if (project == _activeProject)
        {
            ShowActiveSessionPanel();
            return;
        }

        SelectProjectAndShowDetail(project);
    }

    // ---------- Quick launch ----------

    private bool _quickLaunchIconsAsked;

    // Folded, the tiles aren't built and their icons aren't read; the first look at them does both.
    private void RefreshQuickLaunchPanel()
    {
        FoldQuickLaunch.Tag = _quickLaunchApps.Count == 1 ? "1 app" : $"{_quickLaunchApps.Count} apps";
        QuickLaunchPanel.Children.Clear();
        if (!FoldQuickLaunch.IsExpanded) return;
        LoadQuickLaunchIcons();

        foreach (var app in _quickLaunchApps)
            QuickLaunchPanel.Children.Add(BuildQuickLaunchTile(app));

        QuickLaunchPanel.Children.Add(BuildAddQuickLaunchTile());
    }

    // Windows can take its time over an icon (a drive waking up), so it's asked on the side.
    private void LoadQuickLaunchIcons()
    {
        if (_quickLaunchIconsAsked) return;
        _quickLaunchIconsAsked = true;
        var apps = _quickLaunchApps.Where(a => a.Icon == null).ToList();
        if (apps.Count == 0) return;
        var thread = new Thread(() =>
        {
            var icons = apps.Select(a => IconExtractor.GetIcon(a.Path)).ToList();
            Dispatcher.BeginInvoke(() =>
            {
                for (var i = 0; i < apps.Count; i++) apps[i].Icon = icons[i];
                RefreshQuickLaunchPanel();
            });
        }) { IsBackground = true, Name = "Quick Launch icons" };
        thread.SetApartmentState(ApartmentState.STA); // the shell wants one
        thread.Start();
    }

    private Button BuildQuickLaunchTile(QuickLaunchApp app)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new Image
        {
            Source = app.Icon,
            Width = 36,
            Height = 36,
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var nameText = new TextBlock
        {
            Text = app.Name,
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 84
        };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(nameText);

        var button = new Button
        {
            Content = stack,
            Tag = app,
            ToolTip = app.Name
        };
        button.SetResourceReference(StyleProperty, "QuickLaunchTileStyle");
        button.Click += QuickLaunchTile_Click;

        var removeItem = new MenuItem { Header = "Remove" };
        removeItem.Click += (_, _) => RemoveQuickLaunchApp(app);
        button.ContextMenu = new ContextMenu { Items = { removeItem } };

        return button;
    }

    private Button BuildAddQuickLaunchTile()
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var plus = new TextBlock
        {
            Text = "+",
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 2)
        };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        stack.Children.Add(plus);
        var label = new TextBlock
        {
            Text = "Add App",
            FontSize = 11,
            TextAlignment = TextAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        stack.Children.Add(label);

        var button = new Button
        {
            Content = stack,
            ToolTip = "Add an app to Quick Launch"
        };
        button.SetResourceReference(StyleProperty, "QuickLaunchTileStyle");
        button.Click += AddQuickLaunchApp_Click;
        return button;
    }

    private void QuickLaunchTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QuickLaunchApp app } button) return;
        PopAnimate(button);

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = app.Path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't launch \"{app.Name}\":\n{ex.Message}", "Quick Launch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddQuickLaunchApp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Executable (*.exe)|*.exe|All files (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;

        var app = new QuickLaunchApp
        {
            Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName),
            Path = dlg.FileName
        };
        app.Icon = IconExtractor.GetIcon(app.Path);

        _quickLaunchApps.Add(app);
        _quickLaunchStore.Save(_quickLaunchApps);
        RefreshQuickLaunchPanel();
    }

    private void RemoveQuickLaunchApp(QuickLaunchApp app)
    {
        _quickLaunchApps.Remove(app);
        _quickLaunchStore.Save(_quickLaunchApps);
        RefreshQuickLaunchPanel();
    }

    private static string FormatSpan(int totalSeconds)
    {
        var span = TimeSpan.FromSeconds(totalSeconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{span.Minutes}m";
    }

    // ---------- Launch / session (Mode only, no project) ----------

    private async void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (ModesList.SelectedItem is not WorkMode mode) return;
        await BeginSession(mode, null, null, null, workPlaylistId: ModeWorkMusicId, breakPlaylistId: ModeBreakMusicId);
    }

    // ---------- Start session from a Project ----------

    private async void StartProjectSession_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsList.SelectedItem is not Project project) return;

        var dlg = new StartSessionWindow(project, _modes) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;

        await BeginSession(dlg.SelectedMode, project, dlg.SelectedGoal, dlg.TargetMinutes, dlg.CountDown, pomodoro: dlg.Pomodoro,
            workPlaylistId: dlg.WorkPlaylistId, breakPlaylistId: dlg.BreakPlaylistId);
    }

    private async Task BeginSession(WorkMode? mode, Project? project, Goal? goal, int? targetMinutes, bool countDown = false,
        string? deckKeyId = null, PomodoroPlan? pomodoro = null, string? workPlaylistId = null, string? breakPlaylistId = null, DailyGoal? task = null)
    {
        // Starting while another session runs replaces it — log the running one first instead of
        // silently dropping its time.
        if (IsSessionActive)
            FinishSession(askForNote: false);

        if (mode != null)
        {
            var failures = await ModeLauncherService.LaunchAsync(mode);
            if (failures.Count > 0)
            {
                MessageBox.Show(
                    "Some items in this mode failed to launch:\n\n" + string.Join("\n", failures),
                    "Launch Mode", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (mode?.DoNotDisturb == true) DoNotDisturb.TurnOn();
        if (mode?.KeyLight == true && _settingsStore.Load().KeyLightAddress is { Length: > 0 } lightAddress)
            _ = KeyLightService.SessionStartedAsync(lightAddress);

        _activeMode = mode;
        _activeProject = project;
        _activeGoal = goal;
        _activeTask = task;
        RefreshSessionTaskPickers();
        UpdateTimerWidget();
        StartPomodoro(pomodoro);
        _targetMinutes = pomodoro == null ? targetMinutes : null;
        _countDownMode = countDown && _targetMinutes != null;
        _budgetAlertShown = false;
        _sessionStart = DateTime.Now;
        _sessionNotes.Clear();
        _activeSeconds = 0;
        _idleSeconds = 0;
        _isIdle = false;
        _paused = false;
        _deckKeyId = deckKeyId;
        SetIconButton(PauseToggleButton, "\uE769", "Pause");

        BlockNotifications.Children.Clear();
        _pendingBlockRows.Clear();
        CloseAllAlertWindows();
        _blockReminderTimer.Stop();

        TypewriterReveal(ActiveModeName, project?.Name ?? mode?.Name ?? "Session");
        UpdateSessionContextText();

        ActiveStatus.Text = _pomodoro != null ? PomodoroStatus : "Active";
        TimerDisplay.Text = _pomodoro != null ? PomodoroClock
            : _countDownMode && targetMinutes is int initialTarget ? TimeSpan.FromMinutes(initialTarget).ToString(@"hh\:mm\:ss")
            : "00:00:00";

        ShowActiveSessionPanel();

        if (mode != null)
            _blockWatcher.Start(mode);
        _tickTimer.Start();
        StartDriftWatch();
        SoundFx.Play(SoundFx.Start);
        ChooseMusic(mode, workPlaylistId, breakPlaylistId);
        StartSessionMusic();
        UpdateTaskbarProgress();
        BroadcastDeckState();
    }

    private void TickTimer_Tick(object? sender, EventArgs e)
    {
        var idleTime = IdleTimeService.GetIdleTime();

        if (_paused || _onBreak)
        {
            // Paused time (and a Pomodoro break) isn't worked time — it's logged alongside idle time.
            _idleSeconds++;
        }
        else if (idleTime >= IdleThreshold)
        {
            _idleSeconds++;
            if (!_isIdle)
            {
                _isIdle = true;
                ActiveStatus.Text = "Idle — timer paused";
            }
        }
        else
        {
            _activeSeconds++;
            DriftTick();
            if (_isIdle)
            {
                _isIdle = false;
                ActiveStatus.Text = "Active";
            }
        }

        if (_pomodoro != null)
        {
            if (!_paused) AdvancePomodoro();
            TimerDisplay.Text = PomodoroClock;
            ActiveStatus.Text = _paused ? "Paused" : _onBreak ? PomodoroStatus : _isIdle ? "Idle — timer paused" : PomodoroStatus;
        }
        else if (_countDownMode && _targetMinutes is int countDownTarget)
        {
            var remainingSeconds = Math.Max(0, countDownTarget * 60 - _activeSeconds);
            TimerDisplay.Text = TimeSpan.FromSeconds(remainingSeconds).ToString(@"hh\:mm\:ss");
        }
        else
        {
            TimerDisplay.Text = TimeSpan.FromSeconds(_activeSeconds).ToString(@"hh\:mm\:ss");
        }

        if (ActiveSessionBanner.Visibility == Visibility.Visible)
            ActiveSessionBannerText.Text = TimerDisplay.Text;

        _timerPopout?.UpdateDisplay(_activeProject?.Name ?? _activeMode?.Name ?? "Session", TimerDisplay.Text, ActiveStatus.Text);
        UpdateTimerWidget();
        UpdateBlackout();

        if (_targetMinutes is int target && !_budgetAlertShown && _activeSeconds >= target * 60)
        {
            _budgetAlertShown = true;
            ShowBudgetAlert(target);
        }

        // Checkpoint every 10s so a crash or force-kill loses at most a few seconds of
        // tracked time instead of the whole session — recovered on the next launch.
        if ((_activeSeconds + _idleSeconds) % 10 == 0)
        {
            WriteSessionCheckpoint();
            UpdatePaces();
        }

        if (HomePanel.Visibility == Visibility.Visible)
        {
            UpdateTodayCard();
            UpdateNextUpClock();
        }
        UpdateTrayToolTip();
        UpdateTaskbarProgress();
        BroadcastDeckState();
    }

    private static string SessionCheckpointPath => Path.Combine(DataPaths.LocalDir, "active_session.json");

    private void WriteSessionCheckpoint()
    {
        var checkpoint = new SessionCheckpoint
        {
            StartTime = _sessionStart,
            ModeName = _activeMode?.Name ?? "",
            IsStudy = _activeMode?.IsStudy == true,
            ProjectId = _activeProject?.Id,
            ProjectName = _activeProject?.Name,
            GoalId = _activeGoal?.Id,
            GoalName = _activeGoal?.Name,
            TaskId = _activeTask?.Id,
            TaskName = _activeTask?.Text,
            TaskKey = _activeTask?.StableKey,
            ActiveSeconds = _activeSeconds,
            IdleSeconds = _idleSeconds
        };

        try { AtomicFile.WriteAllText(SessionCheckpointPath, JsonSerializer.Serialize(checkpoint)); }
        catch { /* best effort — a missed checkpoint just means slightly more to lose on a crash */ }
    }

    // The session that switched the Key Light on is over: off again, if that's what the user wants.
    private void EndKeyLight(bool wait = false)
    {
        var settings = _settingsStore.Load();
        KeyLightService.SessionEnded(settings.KeyLightAddress, settings.KeyLightOffWhenDone, wait);
    }

    private static void ClearSessionCheckpoint()
    {
        try { File.Delete(SessionCheckpointPath); }
        catch { /* nothing to clean up */ }
    }

    // Session ended by closing the app rather than clicking Finish Session — save the time
    // tracked so far without the finish-note prompt (a modal dialog during shutdown could
    // hang the close), then clear the checkpoint since it's now properly recorded.
    private void FinalizeSessionSilently()
    {
        _tickTimer.Stop();
        DoNotDisturb.Restore();
        EndKeyLight(wait: true);

        if (_activeSeconds > 0)
        {
            var saved = _logService.InsertSession(new SessionRecord
            {
                ModeName = _activeMode?.Name ?? "",
                IsStudy = _activeMode?.IsStudy == true,
                StartTime = _sessionStart,
                EndTime = DateTime.Now,
                ActiveSeconds = _activeSeconds,
                IdleSeconds = _idleSeconds,
                ProjectId = _activeProject?.Id,
                ProjectName = _activeProject?.Name,
                GoalId = _activeGoal?.Id,
                GoalName = _activeGoal?.Name,
                TaskId = _activeTask?.Id,
                TaskName = _activeTask?.Text,
                TaskKey = _activeTask?.StableKey,
                Note = null
            });
            if (!saved) return; // the checkpoint brings it back next time
        }

        ClearSessionCheckpoint();
    }

    // Runs at startup. A leftover checkpoint means the app didn't reach the Closing handler
    // last time (crash, task-kill, power loss) — recover what was tracked up to the last
    // checkpoint instead of silently losing it.
    private void RecoverInterruptedSessionIfAny()
    {
        if (!File.Exists(SessionCheckpointPath)) return;

        var saved = true;
        try
        {
            var checkpoint = JsonSerializer.Deserialize<SessionCheckpoint>(File.ReadAllText(SessionCheckpointPath));
            if (checkpoint != null && checkpoint.ActiveSeconds > 0 && !_logService.HasSessionFrom(checkpoint.StartTime))
            {
                saved = _logService.InsertSession(new SessionRecord
                {
                    ModeName = checkpoint.ModeName,
                    IsStudy = checkpoint.IsStudy,
                    StartTime = checkpoint.StartTime,
                    EndTime = checkpoint.StartTime.AddSeconds(checkpoint.ActiveSeconds + checkpoint.IdleSeconds),
                    ActiveSeconds = checkpoint.ActiveSeconds,
                    IdleSeconds = checkpoint.IdleSeconds,
                    ProjectId = checkpoint.ProjectId,
                    ProjectName = checkpoint.ProjectName,
                    GoalId = checkpoint.GoalId,
                    GoalName = checkpoint.GoalName,
                    TaskId = checkpoint.TaskId,
                    TaskName = checkpoint.TaskName,
                    TaskKey = checkpoint.TaskKey,
                    Note = "Recovered after BijouHub closed unexpectedly"
                });

                var minutes = Math.Max(1, checkpoint.ActiveSeconds / 60);
                var suffix = checkpoint.ProjectName != null ? $" on \"{checkpoint.ProjectName}\"." : ".";
                MessageBox.Show(
                    $"BijouHub didn't close normally last time — recovered {minutes} minute{(minutes == 1 ? "" : "s")} of tracked time{suffix}",
                    "Session Recovered", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception e)
        {
            // Corrupt checkpoint — nothing usable to recover. (A history that can't be read yet is another matter.)
            saved = e is not (IOException or UnauthorizedAccessException);
        }
        if (saved) ClearSessionCheckpoint();
    }

    // Icon-only buttons swap glyph and tooltip (and their accessible name) to show state.
    private static void SetIconButton(Button button, string glyph, string label)
    {
        if (button.Content is TextBlock icon) icon.Text = glyph;
        button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }

    private void UpdateSessionContextText()
    {
        var contextParts = new List<string>();
        if (_activeProject != null && _activeMode != null) contextParts.Add($"via {_activeMode.Name}");
        if (_activeGoal != null) contextParts.Add($"working on: {_activeGoal.Name}");
        if (_targetMinutes is int tm) contextParts.Add(_countDownMode ? $"counting down from {DurationText.Format(tm)}" : $"budget: {DurationText.Format(tm)}");
        if (_pomodoro != null)
            contextParts.Add($"Pomodoro {_pomodoro.FocusMinutes} / {_pomodoro.BreakMinutes} min" + (_pomodoro.Rounds is int r ? $" × {r}" : ""));
        if (_activeMode?.DoNotDisturb == true) contextParts.Add("Do Not Disturb");
        ActiveContextText.Text = string.Join("  •  ", contextParts);
        ActiveContextText.Visibility = contextParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Adds time to the running session: more countdown (or budget), or — for a session that was
    // counting up — a countdown of that length from now. Clears a "time's up" alert.
    private bool ExtendSession(int minutes)
    {
        if (!IsSessionActive || minutes <= 0) return false;

        if (_pomodoro != null)
        {
            ExtendPomodoroPhase(minutes);
            BroadcastDeckState();
            return true;
        }

        if (_targetMinutes is int target)
        {
            // Past the end already: count the extension from now, not from the old target.
            var elapsedMinutes = (int)Math.Ceiling(_activeSeconds / 60.0);
            _targetMinutes = Math.Max(target, elapsedMinutes) + minutes;
        }
        else
        {
            _targetMinutes = (int)Math.Ceiling(_activeSeconds / 60.0) + minutes;
            _countDownMode = true;
        }

        _budgetAlertShown = false;
        _budgetAlertWindow?.Close();
        _budgetAlertWindow = null;
        UpdateSessionContextText();
        BroadcastDeckState();
        return true;
    }

    private void ShowBudgetAlert(int targetMinutes)
    {
        SoundFx.Play(SoundFx.End);

        _budgetAlertWindow?.Close();
        var alert = new BudgetAlertWindow(_activeProject?.Name ?? _activeMode?.Name ?? "session", targetMinutes);
        var workArea = SystemParameters.WorkArea;
        alert.Left = workArea.Right - alert.Width - 16;
        alert.Top = workArea.Bottom - alert.Height - 16;

        alert.Extended += () => ExtendSession(15);
        alert.FinishRequested += () =>
        {
            alert.Close();
            FinishSession_Click(this, new RoutedEventArgs());
        };

        _budgetAlertWindow = alert;
        alert.Show();
    }

    private void OnNewBlockedProcessDetected(string processName, int pid)
    {
        if (_pendingBlockRows.ContainsKey(processName))
        {
            System.Media.SystemSounds.Exclamation.Play();
            return;
        }

        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(new TextBlock
        {
            Text = $"{processName} was opened — blocked in this mode",
            VerticalAlignment = VerticalAlignment.Center
        });

        var allowBtn = new Button { Content = "Allow 10 min", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
        var closeBtn = new Button { Content = "Close it", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
        DockPanel.SetDock(closeBtn, Dock.Right);
        DockPanel.SetDock(allowBtn, Dock.Right);
        allowBtn.Click += (_, _) => AllowBlock(processName);
        closeBtn.Click += (_, _) => CloseBlock(processName);
        row.Children.Add(closeBtn);
        row.Children.Add(allowBtn);
        BlockNotifications.Children.Add(row);
        _pendingBlockRows[processName] = row;

        var alert = new BlockAlertWindow(processName);
        alert.Allowed += () => AllowBlock(processName);
        alert.Dismissed += () => CloseBlock(processName);
        _pendingAlertWindows[processName] = alert;
        RepositionAlerts();
        alert.Show();

        System.Media.SystemSounds.Exclamation.Play();
        _blockReminderTimer.Start();
    }

    private void OnHardBlockedProcessClosed(string processName)
    {
        var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        row.Children.Add(new TextBlock
        {
            Text = $"{processName} was closed automatically — hard-blocked in this mode",
            VerticalAlignment = VerticalAlignment.Center
        });
        BlockNotifications.Children.Add(row);
        System.Media.SystemSounds.Asterisk.Play();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            BlockNotifications.Children.Remove(row);
        };
        timer.Start();
    }

    private void AllowBlock(string processName)
    {
        _blockWatcher.AllowTemporarily(processName, TimeSpan.FromMinutes(10));
        ClearPendingBlock(processName);
    }

    private void CloseBlock(string processName)
    {
        BlockWatcher.CloseProcess(processName);
        ClearPendingBlock(processName);
    }

    private void ClearPendingBlock(string processName)
    {
        if (_pendingBlockRows.Remove(processName, out var row))
            BlockNotifications.Children.Remove(row);

        if (_pendingAlertWindows.Remove(processName, out var alert))
            alert.Close();

        RepositionAlerts();

        if (_pendingBlockRows.Count == 0)
            _blockReminderTimer.Stop();
    }

    private void CloseAllAlertWindows()
    {
        foreach (var alert in _pendingAlertWindows.Values)
            alert.Close();
        _pendingAlertWindows.Clear();

        _budgetAlertWindow?.Close();
        _budgetAlertWindow = null;
    }

    private void RepositionAlerts()
    {
        var workArea = SystemParameters.WorkArea;
        const double margin = 16;
        const double gap = 10;
        var bottom = workArea.Bottom - margin;

        foreach (var alert in _pendingAlertWindows.Values)
        {
            alert.Left = workArea.Right - alert.Width - margin;
            alert.Top = bottom - alert.Height;
            bottom -= alert.Height + gap;
        }
    }

    private void FinishSession_Click(object sender, RoutedEventArgs e) => FinishSession(askForNote: true);

    // askForNote is false when the session is ended from the Stream Deck — a modal prompt
    // would pop up mid-work with nobody at the window expecting it.
    private void FinishSession(bool askForNote)
    {
        if (_activeMode == null && _activeProject == null) return;

        // The focus screen is topmost and covers a whole monitor: the note prompt below would open
        // behind it with no way to reach it. The session is over, so it goes first.
        _blackout?.Close();

        _tickTimer.Stop();
        StopSessionMusic();
        _blockWatcher.Stop();
        _blockReminderTimer.Stop();
        _pendingBlockRows.Clear();
        CloseAllAlertWindows();
        _timerPopout?.Close();
        _timerPopout = null;

        string? note = null;
        var finishedProject = _activeProject;
        if (finishedProject != null && askForNote)
        {
            var noteDlg = new FinishNoteWindow { Owner = DialogOwner };
            if (noteDlg.ShowDialog() == true)
                note = noteDlg.Note;

            if (!string.IsNullOrEmpty(note))
            {
                finishedProject.Notes.Add(new ProjectNote { Text = note });
                _projectStore.Save(_projects);
            }
        }

        var logged = new SessionRecord
        {
            ModeName = _activeMode?.Name ?? "",
            IsStudy = _activeMode?.IsStudy == true,
            StartTime = _sessionStart,
            EndTime = DateTime.Now,
            ActiveSeconds = _activeSeconds,
            IdleSeconds = _idleSeconds,
            ProjectId = finishedProject?.Id,
            ProjectName = finishedProject?.Name,
            GoalId = _activeGoal?.Id,
            GoalName = _activeGoal?.Name,
            TaskId = _activeTask?.Id,
            TaskName = _activeTask?.Text,
            TaskKey = _activeTask?.StableKey,
            Note = note
        };
        var saved = _logService.InsertSession(logged);
        StopDriftWatch();
        InvalidateTodayLogged();
        if (saved) ClearSessionCheckpoint(); // until then it's what would bring the session back

        var finishedMode = _activeMode;
        _activeMode = null;
        _activeProject = null;
        _activeGoal = null;
        _activeTask = null;
        _targetMinutes = null;
        _countDownMode = false;
        _paused = false;
        _deckKeyId = null;
        StartPomodoro(null);
        DoNotDisturb.Restore();
        EndKeyLight();
        UpdateTimerWidget();
        UpdateBlackout();
        UpdateTaskbarProgress();
        BroadcastDeckState();
        UpdateDailyProgress();
        if (askForNote) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => ShowWins(logged));

        // Notes jotted on the focus screen are waiting in today's notes: land where they are.
        if (_sessionNotes.Count > 0)
        {
            if (finishedProject != null) PersistAndRefreshProjectList();
            NavHome_Click(this, new RoutedEventArgs());
            return;
        }

        if (finishedProject != null)
        {
            PersistAndRefreshProjectList();
            SelectProjectAndShowDetail(finishedProject);
        }
        else if (ModesList.SelectedItem is WorkMode selected && selected == finishedMode)
        {
            ShowModeDetail(finishedMode);
        }
        else
        {
            ShowEmptyState();
        }
    }

    // ---------- Today's goals ----------

    private readonly DailyPlanStore _dailyStore = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<DailyGoal> _dailyGoals = new();
    private DailyPlan? _today;
    private bool _loadingDailyPlan;
    private bool _reorderingGoals;
    private System.Windows.Threading.DispatcherTimer? _notesSaveTimer;

    // Set up once: the reorder behavior and change tracking hold on to this one collection.
    private void InitDailyGoals()
    {
        DailyGoalsList.ItemsSource = _dailyGoals;
        ListReorderBehavior.Enable(DailyGoalsList, _dailyGoals);

        // The list's own (disabled) scroller would swallow the wheel; let the home page scroll instead.
        DailyGoalsList.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            HomePanel.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        };
        _dailyGoals.CollectionChanged += (_, e) =>
        {
            if (_loadingDailyPlan || _applyingRemote) return;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move && !_reorderingGoals)
            {
                PinStarredGoals();
                SaveTaskOrder(); // dragged by hand
            }
            SaveDailyPlan();
            RefreshSessionTaskPickers();
            RefreshTasksPopout();
        };

        // The dropdown's popup takes focus outside the bar; keep the picker shown, then hand typing back.
        DailyGoalProjectCombo.DropDownOpened += (_, _) => UpdateAddGoalBar();
        DailyGoalProjectCombo.DropDownClosed += (_, _) =>
        {
            DailyGoalInput.Focus();
            UpdateAddGoalBar();
        };

        _notesSaveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _notesSaveTimer.Tick += (_, _) =>
        {
            _notesSaveTimer.Stop();
            SaveDailyPlan();
        };
    }

    // Reloads only when the day changed (or on first show), so edits in progress aren't clobbered.
    private void LoadDailyPlan()
    {
        var key = DailyPlanStore.Key(DateTime.Today);
        if (_today?.Date == key) return;

        var workingOn = _activeTask?.StableKey;
        _loadingDailyPlan = true;
        try
        {
            foreach (var goal in _dailyGoals) goal.PropertyChanged -= DailyGoal_PropertyChanged;
            _dailyGoals.Clear();

            _today = _dailyStore.LoadDay(DateTime.Today);
            var unfinished = _dailyStore.TakeUnfinished(_today); // a new day starts with what the last one left
            foreach (var goal in _today.Goals.Concat(unfinished))
            {
                goal.PropertyChanged += DailyGoal_PropertyChanged;
                _dailyGoals.Add(goal);
            }
            ApplyTaskOrder();
            // Working past midnight: the session keeps its task, and it's on the new day's My Day.
            if (workingOn != null)
            {
                _activeTask = _dailyGoals.FirstOrDefault(g => g.StableKey == workingOn);
                if (_activeTask is { Done: false }) MyDay.Add(_activeTask, TodayKey);
            }
            DailyNotesBox.Text = _today.Notes ?? "";
            SummarizeNotes();
            _dayView = DayView.Today; // and opens on My Day, with nothing picked yet
            _suggestOpen = null;
            _suggestEvery = false;
        }
        finally
        {
            _loadingDailyPlan = false;
        }
        SaveDailyPlan(); // keeps goals moved over from the plan

        if (workingOn != null) RefreshSessionTaskPickers();
        RefreshGoalScope();
        UpdateDailyProgress();
        RefreshPastNotes();
    }

    private void SaveDailyPlan()
    {
        if (_today == null || _loadingDailyPlan) return;
        _today.Goals = _dailyGoals.ToList();
        _today.Notes = string.IsNullOrWhiteSpace(DailyNotesBox.Text) ? null : DailyNotesBox.Text;
        _dailyStore.SaveDay(_today);
        UpdateDailyProgress();
        BroadcastDeckGoals();
    }

    private bool _progressQueued;

    // One change can ask for this several times over. It's done once, before the next frame is drawn.
    private void UpdateDailyProgress()
    {
        if (_progressQueued) return;
        _progressQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _progressQueued = false;
            ShowDailyProgress();
        }, DispatcherPriority.DataBind);
    }

    // Everything on screen that sums the tasks up. Home's own parts wait until Home is looked at.
    private void ShowDailyProgress()
    {
        foreach (var goal in _dailyGoals) goal.IsMyDay = OnMyDay(goal);
        RefreshTasksPage();
        if (CalendarPanel.Visibility == Visibility.Visible && _editEvent == null && _gesture?.Active != true) RefreshCalendarPage();
        if (HomePanel.Visibility != Visibility.Visible) return;

        var visible = _dailyGoals.Where(InScope).ToList();
        var total = visible.Count;
        var done = visible.Count(g => g.Done);
        BuildScopeTabs(ScopeGroups());
        RefreshDayTabs();
        DailyProgressText.Text = total == 0 ? "" : _dayView switch
        {
            DayView.Tomorrow => $"{total} planned",
            DayView.Upcoming => $"{total} upcoming",
            _ => done == total ? $"All {total} done" : $"{done} of {total} done"
        };
        UpdateCompletedSection();
        RefreshSuggestions();
        RefreshNextUp();
        RefreshPlan();
    }

    private void DailyGoal_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_applyingRemote || _relinking) return;
        if (e.PropertyName is nameof(DailyGoal.IsEditing) or nameof(DailyGoal.HasProject) or nameof(DailyGoal.ChipText)
            or nameof(DailyGoal.DueChip) or nameof(DailyGoal.DueOverdue) or nameof(DailyGoal.ChannelColor)
            or nameof(DailyGoal.PaceFraction) or nameof(DailyGoal.HasPace) or nameof(DailyGoal.PaceText)
            or nameof(DailyGoal.ProjectChip) or nameof(DailyGoal.NoProject) or nameof(DailyGoal.IsMyDay)) return;
        if (e.PropertyName == nameof(DailyGoal.IsLeaving))
        {
            UpdateDailyProgress();
            return;
        }
        if (e.PropertyName == nameof(DailyGoal.Done) && sender is DailyGoal ticked) LetGo(ticked);
        if (e.PropertyName == nameof(DailyGoal.Starred)) PinStarredGoals();
        SaveDailyPlan();
        if (e.PropertyName is nameof(DailyGoal.Done) or nameof(DailyGoal.Text) or nameof(DailyGoal.Due) or nameof(DailyGoal.Group))
        {
            RefreshSessionTaskPickers();
            RefreshTasksPopout();
        }
        if (sender is DailyGoal goal) PushGoalChange(goal, e.PropertyName);
    }

    private void SaveTaskOrder()
    {
        try { TaskOrder.Save(DataPaths.SyncDir, _dailyGoals.Select(g => g.StableKey).ToList()); }
        catch (Exception e) { ErrorLog.Write("Couldn't save the task order: " + e.Message); }
    }

    // Puts the list in the order it was last dragged into, here or on the phone.
    private void ApplyTaskOrder()
    {
        var order = TaskOrder.Load(DataPaths.SyncDir);
        if (order.Count == 0) return;
        var desired = TaskOrder.Sort(_dailyGoals, g => g.StableKey, order).OrderBy(g => g.Starred ? 0 : 1).ToList();
        _reorderingGoals = true;
        try
        {
            for (var i = 0; i < desired.Count; i++)
            {
                var current = _dailyGoals.IndexOf(desired[i]);
                if (current != i) _dailyGoals.Move(current, i);
            }
        }
        finally
        {
            _reorderingGoals = false;
        }
    }

    // Starred goals sit above the rest; within each group the user's drag order is kept.
    private void PinStarredGoals()
    {
        var desired = _dailyGoals.OrderBy(g => g.Starred ? 0 : 1).ToList();
        _reorderingGoals = true;
        try
        {
            for (var i = 0; i < desired.Count; i++)
            {
                var current = _dailyGoals.IndexOf(desired[i]);
                if (current != i) _dailyGoals.Move(current, i);
            }
        }
        finally
        {
            _reorderingGoals = false;
        }
    }

    private void AddDailyGoal(DailyGoal goal)
    {
        goal.ChipText = ChipFor(goal);
        goal.ChannelColor = ChannelColorOf(goal);
        goal.PropertyChanged += DailyGoal_PropertyChanged;
        _dailyGoals.Add(goal);
        if (goal.Starred) PinStarredGoals();
        if (GoogleMode) QueueGoogleCreate(goal);
    }

    private void DailyGoalInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DailyGoalInput.Clear();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;

        var text = DailyGoalInput.Text.Trim();
        if (text.Length == 0) return;

        LoadDailyPlan(); // past midnight, the new goal belongs to the new day
        var goal = NewGoal(text);
        AddDailyGoal(goal);
        DailyGoalInput.Clear();
        ClearPendingDue();
        Dispatcher.BeginInvoke(() => ShowArrival(goal), DispatcherPriority.Loaded);
    }

    // Clicking anywhere on the bar (the "+", the padding) puts the cursor in it.
    private void AddGoalBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInside<ComboBox>(source)) return;
        DailyGoalInput.Focus();
        e.Handled = true;
    }

    private static bool IsInside<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = element; current != null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
            if (current is T) return true;
        return false;
    }

    private void AddGoalBar_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateAddGoalBar();

    private void DailyGoalProjectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if ((DailyGoalProjectCombo.SelectedItem as ComboBoxItem)?.Tag == NewListTag)
        {
            CreateGoogleListFromPicker();
            return;
        }
        UpdateAddGoalBar();
    }

    // The date and project pickers stay out of the way until something's typed, or picked.
    private void UpdateAddGoalBar()
    {
        var active = DailyGoalInput.Text.Length > 0 || DailyGoalProjectCombo.IsDropDownOpen || (DuePopup.IsOpen && _dueTarget == null);
        UpdateAddGoalDue(active);
        var projectPicked = PickedTarget().Name != null;
        DailyGoalProjectCombo.Visibility = active || projectPicked ? Visibility.Visible : Visibility.Collapsed;
        AddGoalGlyph.Text = active ? "○" : "+";
        AddGoalGlyph.FontSize = active ? 18 : 22;
    }

    private void DailyGoalInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        DailyGoalPlaceholder.Visibility = DailyGoalInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAddGoalBar();

        // A pasted list arrives in one go — each line becomes its own goal.
        if (DailyGoalInput.Text.IndexOfAny(new[] { '\n', '\r' }) < 0) return;
        var lines = DailyGoalInput.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        DailyGoalInput.Clear();
        LoadDailyPlan();
        foreach (var line in lines)
            AddDailyGoal(NewGoal(line.TrimStart('-', '*', '•', ' ')));
        ClearPendingDue(); // a pasted list all gets the date that was picked
    }

    private static readonly object NewListTag = new();

    // The list new goals go to, from the current tab's lists (with no Google connection: a
    // project or none). Keeps its choice across refreshes so a run of goals for one list only
    // needs picking once.
    private void RefreshDailyProjectCombo(string? selectKey = null)
    {
        var keep = selectKey ?? PickedTarget().Key;

        DailyGoalProjectCombo.Items.Clear();
        foreach (var target in TargetsFor(_goalScope))
            DailyGoalProjectCombo.Items.Add(new ComboBoxItem { Content = target.Label, Tag = target });
        if (GoogleMode)
            DailyGoalProjectCombo.Items.Add(new ComboBoxItem { Content = "+ New list…", Tag = NewListTag });

        var items = DailyGoalProjectCombo.Items.OfType<ComboBoxItem>().ToList();
        DailyGoalProjectCombo.SelectedItem = items.FirstOrDefault(i => (i.Tag as ListTarget)?.Key == keep) ?? items.FirstOrDefault();
    }

    private ListTarget PickedTarget() =>
        (DailyGoalProjectCombo.SelectedItem as ComboBoxItem)?.Tag as ListTarget
        ?? TargetsFor(_goalScope).FirstOrDefault()
        ?? new ListTarget(EditingGroup, null, null, "No project");

    private DailyGoal NewGoal(string text)
    {
        var target = PickedTarget();
        var (due, time) = NewGoalDue();
        var goal = new DailyGoal
        {
            Text = text,
            Group = target.Group,
            ProjectId = target.ProjectId,
            ProjectName = target.Name,
            Due = due,
            DueTime = time
        };
        if (_dayView == DayView.Today && !goal.IsPlannedAfter(TodayKey)) goal.MyDay = TodayKey;
        return goal;
    }

    private static DailyGoal? GoalOf(object sender) => (sender as FrameworkElement)?.DataContext as DailyGoal;

    private void DailyGoalStar_Click(object sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is DailyGoal goal) goal.Starred = !goal.Starred;
    }

    private void DailyGoalDelete_Click(object sender, RoutedEventArgs e)
    {
        if (GoalOf(sender) is DailyGoal goal) DeleteGoal(goal);
    }

    private void DailyGoalText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || GoalOf(sender) is not DailyGoal goal) return;
        goal.IsEditing = true;
        e.Handled = true;
    }

    private void DailyGoalEditor_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible) return;
        box.Text = GoalOf(box)?.Text ?? "";
        box.Focus();
        box.SelectAll();
    }

    private void DailyGoalEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || GoalOf(box) is not DailyGoal goal) return;
        if (e.Key == Key.Enter)
        {
            CommitGoalEdit(box, goal);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            goal.IsEditing = false;
            e.Handled = true;
        }
    }

    private void DailyGoalEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box && GoalOf(box) is DailyGoal { IsEditing: true } goal)
            CommitGoalEdit(box, goal);
    }

    private static void CommitGoalEdit(TextBox box, DailyGoal goal)
    {
        var text = box.Text.Trim();
        if (text.Length > 0) goal.Text = text;
        goal.IsEditing = false;
    }

    // The project chip (on Home and on the Tasks page) opens a picker of projects and lists.
    private void DailyGoalChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DailyGoal goal } chip) ShowProjectPicker(goal, chip);
        e.Handled = true;
    }

    private void ShowProjectPicker(DailyGoal goal, FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        AddTargetItems(menu.Items, goal);
        menu.IsOpen = true;
    }

    // The projects (and, with Google Tasks, the lists) a goal can belong to, the current one ticked.
    private void AddTargetItems(ItemCollection items, DailyGoal goal)
    {
        var menuScope = !GoogleMode ? EditingGroup : _goalScope == AllScope ? AllScope : GoogleGoalsSync.GroupOf(goal);
        foreach (var target in TargetsFor(menuScope))
        {
            var item = new MenuItem { Header = target.Label, IsCheckable = true, IsChecked = IsTargetOf(target, goal) };
            item.Click += (_, _) => RelinkGoal(goal, target);
            items.Add(item);
        }
    }

    private static DependencyObject VisualTreeHelperParentGrid(DependencyObject element)
    {
        var current = System.Windows.Media.VisualTreeHelper.GetParent(element);
        while (current is not null && !(current is Grid { ContextMenu: not null }))
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        return current ?? element;
    }

    private void DailyGoalRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu, DataContext: DailyGoal goal })
            BuildGoalMenu(menu, goal);
    }

    private void BuildGoalMenu(ContextMenu menu, DailyGoal goal)
    {
        menu.Items.Clear();
        void Add(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }

        var planned = goal.IsPlannedAfter(TodayKey);
        if (!goal.Done)
        {
            Add("Start working on it", () => _ = StartOn(goal, null, null));
            if (OnMyDay(goal)) Add("Take off My Day", () => SetMyDay(goal, false));
            else Add("Add to My Day", () => SetMyDay(goal, true));
            Add("Block out an hour today", () => BlockOut(goal, DateTime.Today));
            menu.Items.Add(new Separator());
        }
        if (planned) Add("Move to today", () => MoveGoalToDay(goal, tomorrow: false));
        else Add("Move to tomorrow", () => MoveGoalToDay(goal, tomorrow: true));
        Add("Date and time…", () => OpenDuePicker(menu.PlacementTarget ?? DailyGoalsList, goal));
        Add(goal.Starred ? "Unstar" : "Star (pin to top)", () => goal.Starred = !goal.Starred);
        Add(goal.HasPace ? "Pace… (change or remove)" : "Set a pace…", () => SetPace(goal));
        var link = new MenuItem { Header = GoogleMode ? "Project / list" : "Project" };
        AddTargetItems(link.Items, goal);
        menu.Items.Add(link);
        Add("Edit", () => goal.IsEditing = true);
        menu.Items.Add(new Separator());
        Add("Delete", () => DeleteGoal(goal));
    }

    private void DailyNotesBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingDailyPlan || _notesSaveTimer == null) return;
        SummarizeNotes();
        _notesSaveTimer.Stop();
        _notesSaveTimer.Start();
    }

    private void DailyNotesBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_notesSaveTimer?.IsEnabled != true) return;
        _notesSaveTimer.Stop();
        SaveDailyPlan();
    }

    // ---------- Mode timers ----------

    private void RefreshModeTimers(WorkMode mode)
    {
        ModeTimerTiles.Children.Clear();
        foreach (var minutes in mode.TimerMinutes.Order())
            ModeTimerTiles.Children.Add(BuildModeTimerTile(mode, minutes));
        foreach (var plan in mode.PomodoroTimers.Select(DurationText.TryParsePomodoro).OfType<PomodoroPlan>())
            ModeTimerTiles.Children.Add(BuildPomodoroTile(mode, plan));
    }

    private Button BuildModeTimerTile(WorkMode mode, int minutes)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var play = new TextBlock { Text = "", FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
        play.SetResourceReference(StyleProperty, "IconGlyph");
        play.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        stack.Children.Add(play);

        // Same face as the timer screen, so the tile reads as the countdown it starts.
        var length = new TextBlock { Text = DurationText.Format(minutes), FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
        length.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        length.SetResourceReference(TextBlock.FontFamilyProperty, "TimerFont");
        length.SetResourceReference(TextBlock.FontWeightProperty, "TimerFontWeight");
        stack.Children.Add(length);

        var button = new Button
        {
            Content = stack,
            Height = 72,
            ToolTip = $"Launch {mode.Name} and count down from {DurationText.Format(minutes)}"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{DurationText.Format(minutes)} timer");
        button.SetResourceReference(StyleProperty, "QuickLaunchTileStyle");
        button.Click += async (_, _) => await StartModeTimer(mode, minutes);

        var remove = new MenuItem { Header = "Remove timer" };
        remove.Click += (_, _) =>
        {
            mode.TimerMinutes.Remove(minutes);
            _modeStore.Save(_modes);
            RefreshModeTimers(mode);
            UpdateModeTimerInput();
        };
        button.ContextMenu = new ContextMenu { Items = { remove } };
        return button;
    }

    private Task StartModeTimer(WorkMode mode, int minutes) =>
        BeginSession(mode, null, null, minutes, countDown: true, workPlaylistId: ModeWorkMusicId, breakPlaylistId: ModeBreakMusicId);

    private Task StartModePomodoro(WorkMode mode, PomodoroPlan plan) =>
        BeginSession(mode, null, null, plan.FocusMinutes, pomodoro: plan, workPlaylistId: ModeWorkMusicId, breakPlaylistId: ModeBreakMusicId);

    // A saved "25/5": focus and break lengths on one tile.
    private Button BuildPomodoroTile(WorkMode mode, PomodoroPlan plan)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var label = new TextBlock { Text = plan.Rounds is int r ? $"POMODORO ×{r}" : "POMODORO", FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        stack.Children.Add(label);

        var length = new TextBlock { Text = $"{plan.FocusMinutes}/{plan.BreakMinutes}", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
        length.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        length.SetResourceReference(TextBlock.FontFamilyProperty, "TimerFont");
        length.SetResourceReference(TextBlock.FontWeightProperty, "TimerFontWeight");
        stack.Children.Add(length);

        var button = new Button
        {
            Content = stack,
            Height = 72,
            ToolTip = $"Launch {mode.Name}: {plan.FocusMinutes} min focus, {plan.BreakMinutes} min break, " + (plan.Rounds is int n ? $"{n} rounds" : "repeating")
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"Pomodoro {plan.FocusMinutes} {plan.BreakMinutes}" + (plan.Rounds is int count ? $" x{count}" : ""));
        button.SetResourceReference(StyleProperty, "QuickLaunchTileStyle");
        button.Click += async (_, _) => await StartModePomodoro(mode, plan);

        var remove = new MenuItem { Header = "Remove timer" };
        remove.Click += (_, _) =>
        {
            mode.PomodoroTimers.Remove(plan.ToString());
            _modeStore.Save(_modes);
            RefreshModeTimers(mode);
            UpdateModeTimerInput();
        };
        button.ContextMenu = new ContextMenu { Items = { remove } };
        return button;
    }

    // The timer box takes a length ("45") or a Pomodoro ("25/5").
    private async Task StartFromTimerBox()
    {
        if (ModesList.SelectedItem is not WorkMode mode) return;
        if (DurationText.TryParsePomodoro(ModeTimerBox.Text) is PomodoroPlan plan) await StartModePomodoro(mode, plan);
        else if (DurationText.TryParseMinutes(ModeTimerBox.Text) is int minutes) await StartModeTimer(mode, minutes);
    }

    private void ModeTimerBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateModeTimerInput();

    private async void ModeTimerBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await StartFromTimerBox();
    }

    private async void ModeTimerStart_Click(object sender, RoutedEventArgs e) => await StartFromTimerBox();

    private void ModeTimerSave_Click(object sender, RoutedEventArgs e)
    {
        if (ModesList.SelectedItem is not WorkMode mode) return;
        if (DurationText.TryParsePomodoro(ModeTimerBox.Text) is PomodoroPlan plan)
        {
            if (mode.PomodoroTimers.Contains(plan.ToString())) return;
            mode.PomodoroTimers.Add(plan.ToString());
            _modeStore.Save(_modes);
            RefreshModeTimers(mode);
            ModeTimerBox.Text = "";
            return;
        }
        if (DurationText.TryParseMinutes(ModeTimerBox.Text) is not int minutes) return;
        if (mode.TimerMinutes.Contains(minutes)) return;

        mode.TimerMinutes.Add(minutes);
        _modeStore.Save(_modes);
        RefreshModeTimers(mode);
        ModeTimerBox.Text = "";
    }

    private void UpdateModeTimerInput()
    {
        var text = ModeTimerBox.Text;
        var minutes = DurationText.TryParseMinutes(text);
        var pomodoro = DurationText.TryParsePomodoro(text);
        var selected = ModesList.SelectedItem as WorkMode;
        var alreadySaved = selected != null &&
            (pomodoro != null ? selected.PomodoroTimers.Contains(pomodoro.ToString()) : minutes is int m && selected.TimerMinutes.Contains(m));
        var valid = minutes != null || pomodoro != null;

        ModeTimerPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ModeTimerStartButton.IsEnabled = valid;
        ModeTimerSaveButton.IsEnabled = valid && !alreadySaved;
        ModeTimerSaveButton.ToolTip = alreadySaved ? "Already saved on this mode" : "Save this length as a timer on the mode";

        string hint;
        string brush = "MutedTextBrush";
        if (string.IsNullOrWhiteSpace(text))
            hint = "";
        else if (pomodoro != null)
            hint = $"{pomodoro.FocusMinutes} min focus, {pomodoro.BreakMinutes} min break, " + (pomodoro.Rounds is int rounds ? $"{rounds} rounds." : "on repeat. Add x4 for 4 rounds.");
        else if (minutes is int length)
            hint = $"Counts down from {DurationText.Format(length)}.";
        else
        {
            hint = "Can't read that — try 45, 1:30, 2h, or 25/5 (25/5x4) for a Pomodoro.";
            brush = "DangerBrush";
        }
        ModeTimerHint.Text = hint;
        ModeTimerHint.Visibility = hint.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ModeTimerHint.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    // ---------- Pause ----------

    private void PauseToggle_Click(object sender, RoutedEventArgs e) => TogglePause();

    private void TogglePause()
    {
        if (!IsSessionActive) return;

        _paused = !_paused;
        _isIdle = false;
        ActiveStatus.Text = _paused ? "Paused" : _pomodoro != null ? PomodoroStatus : "Active";
        SetIconButton(PauseToggleButton, _paused ? "\uE768" : "\uE769", _paused ? "Resume" : "Pause");
        _timerPopout?.UpdateDisplay(_activeProject?.Name ?? _activeMode?.Name ?? "Session", TimerDisplay.Text, ActiveStatus.Text);
        UpdateBlackout();
        BroadcastDeckState();
    }

    // ---------- Stream Deck ----------

    private JsonObject DeckState() => new()
    {
        ["type"] = "state",
        ["active"] = IsSessionActive,
        ["keyId"] = _deckKeyId,
        ["title"] = _activeProject?.Name ?? _activeMode?.Name,
        ["targetSeconds"] = _countDownMode && _targetMinutes is int target ? target * 60 : null,
        ["activeSeconds"] = _activeSeconds,
        ["paused"] = _paused,
        ["idle"] = _isIdle && !_paused,
        ["todaySeconds"] = TodayWorkedSeconds,
        ["poppedOut"] = _timerPopout != null,
        ["widgetsOnTop"] = _widgetsOnTop,
        ["pomodoro"] = DeckPomodoro(),
        ["dailyTargetSeconds"] = _dailyTargetMinutes * 60
    };

    private void BroadcastDeckState() => _deckBridge.Broadcast(DeckState());

    private DateTime _todayLoggedDay;
    private int _todayLoggedSeconds;

    // Time already logged today, read once per day and refreshed whenever a session is saved.
    private int TodayLoggedSeconds()
    {
        if (_todayLoggedDay != DateTime.Today) InvalidateTodayLogged();
        return _todayLoggedSeconds;
    }

    private void InvalidateTodayLogged()
    {
        _boardBuiltAt = DateTime.MinValue; // time per project changed too
        _todayLoggedDay = DateTime.Today;
        _todayLoggedSeconds = _logService.GetTodayTotalSeconds();
        UpdatePaces();
    }

    // Open goals for the deck's Next Goal key, starred first, in the user's order: My Day's, like Home
    // shows, or every one that isn't dated later while nothing's been picked for today.
    private JsonObject DeckGoals()
    {
        var picked = _dailyGoals.Any(OnMyDay);
        var open = _dailyGoals.Where(g => !g.Done && (picked ? OnMyDay(g) : !g.IsPlannedAfter(TodayKey))).OrderBy(g => g.Starred ? 0 : 1).ToList();
        return new JsonObject
        {
            ["type"] = "goals",
            ["open"] = open.Count,
            ["done"] = _dailyGoals.Count(g => g.Done),
            ["items"] = new JsonArray(open.Take(30).Select(g => (JsonNode)new JsonObject
            {
                ["id"] = g.Id,
                ["text"] = g.Text,
                ["starred"] = g.Starred,
                ["label"] = g.ChipText
            }).ToArray())
        };
    }

    private void BroadcastDeckGoals() => _deckBridge.Broadcast(DeckGoals());

    // Brings BijouHub forward when a key asks (e.g. tapping Current Session with nothing running).
    private void BringToFront()
    {
        ForegroundWindow.Raise(this);
        Focus();
    }

    // Runs on the UI thread (the bridge marshals every command here). The reply goes back to
    // the plugin that asked; state changes also reach every connected plugin via broadcast.
    private JsonObject? HandleDeckCommand(JsonObject request)
    {
        switch ((string?)request["type"])
        {
            case "catalog":
                return new JsonObject
                {
                    ["modes"] = new JsonArray(_modes.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["name"] = m.Name }).ToArray()),
                    ["projects"] = new JsonArray(_projects.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["name"] = p.Name }).ToArray())
                };

            case "state":
                return DeckState();

            case "start":
                return StartFromDeck(request);

            case "pause":
                TogglePause();
                return DeckState();

            case "finish":
                FinishSession(askForNote: false);
                return DeckState();

            case "extend":
                var extendBy = request["minutes"] is JsonValue ev && ev.TryGetValue<int>(out var em) ? em : 15;
                return ExtendSession(extendBy) ? DeckState() : new JsonObject { ["error"] = "No session is running" };

            case "goals":
                return DeckGoals();

            case "completeGoal":
                var goalId = (string?)request["goalId"]; // "id" is the request id the bridge replies with
                var done = _dailyGoals.FirstOrDefault(g => g.Id == goalId);
                if (done == null) return new JsonObject { ["error"] = "That goal is gone" };
                done.Done = true; // saves, syncs to Google and re-broadcasts the list
                return DeckGoals();

            case "focus":
                BringToFront();
                return new JsonObject { ["ok"] = true };

            case "capture":
                // After replying, so the plugin isn't left waiting on a window.
                Dispatcher.BeginInvoke(ShowQuickCapture);
                return new JsonObject { ["ok"] = true };

            case "target":
                Dispatcher.BeginInvoke(() =>
                {
                    BringToFront();
                    PromptDailyTarget();
                });
                return new JsonObject { ["ok"] = true };

            case "widgetsOnTop":
                // "on" picks a side; without it the key toggles.
                SetWidgetsOnTop(request["on"] is JsonValue ov && ov.TryGetValue<bool>(out var on) ? on : !_widgetsOnTop);
                return DeckState();

            case "popout":
                if (!IsSessionActive) return new JsonObject { ["error"] = "No session is running" };
                // "show" picks a side; without it the key toggles.
                SetTimerPopout(request["show"] is JsonValue sv && sv.TryGetValue<bool>(out var show) ? show : _timerPopout == null);
                return DeckState();

            default:
                return new JsonObject { ["error"] = "Unknown command" };
        }
    }

    private JsonObject StartFromDeck(JsonObject request)
    {
        var keyId = (string?)request["keyId"];
        var modeId = (string?)request["modeId"];
        var modeName = (string?)request["modeName"];
        var projectId = (string?)request["projectId"];
        var minutes = request["minutes"] is JsonValue m && m.TryGetValue<int>(out var parsed) && parsed > 0 ? parsed : (int?)null;
        // A Pomodoro key sends its break too: focus for `minutes`, break for `breakMinutes`, repeat.
        var rounds = request["rounds"] is JsonValue rv && rv.TryGetValue<int>(out var r) && r > 0 ? r : (int?)null;
        var pomodoro = minutes is int focus && request["breakMinutes"] is JsonValue b && b.TryGetValue<int>(out var rest) && rest > 0
            ? new PomodoroPlan(focus, rest, rounds)
            : null;

        // Match by id, then by name, so a key still works after its mode is recreated.
        var mode = _modes.FirstOrDefault(x => x.Id == modeId)
                   ?? _modes.FirstOrDefault(x => string.Equals(x.Name, modeName, StringComparison.OrdinalIgnoreCase));
        var project = string.IsNullOrEmpty(projectId) ? null : _projects.FirstOrDefault(x => x.Id == projectId);
        if (mode == null && project == null)
            return new JsonObject { ["error"] = "Mode not found — pick one in the key's settings" };

        // A second press while modes are still launching would otherwise start twice.
        if (_sessionStarting) return DeckState();

        // A session already running (from the app or another key) is logged and replaced by BeginSession.
        _ = StartDeckSessionAsync(mode, project, minutes, keyId, pomodoro);
        return new JsonObject { ["ok"] = true };
    }

    private async Task StartDeckSessionAsync(WorkMode? mode, Project? project, int? minutes, string? keyId, PomodoroPlan? pomodoro)
    {
        _sessionStarting = true;
        try
        {
            if (project != null) ProjectsList.SelectedItem = project;
            await BeginSession(mode, project, null, minutes, countDown: minutes != null, deckKeyId: keyId, pomodoro: pomodoro);
        }
        finally
        {
            _sessionStarting = false;
        }
    }

    private void OpenStreamDeck_Click(object sender, RoutedEventArgs e)
    {
        var win = new StreamDeckWindow(() => _deckBridge.ClientCount) { Owner = DialogOwner };
        win.ShowDialog();
    }

    // ---------- Session log ----------

    private void SessionLog_Click(object sender, RoutedEventArgs e)
    {
        var win = new SessionLogWindow(_logService, _projects) { Owner = DialogOwner };
        win.ShowDialog();

        // Time moved onto a project changes its "time spent" and the home totals.
        if (!win.AssignmentsChanged) return;
        _boardBuiltAt = DateTime.MinValue;
        if (ProjectDetailPanel.Visibility == Visibility.Visible && _detailProject != null)
            ShowProjectDetail(_detailProject);
        else if (HomePanel.Visibility == Visibility.Visible)
            ShowHome();
    }

    // ---------- Sync folder ----------

    private void UpdateStartupButtonLabel()
    {
        StartupItem.IsChecked = StartupService.IsEnabled;
    }

    // The gear at the foot of the sidebar: everything that isn't daily work, each with its name.
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        UpdateStartupButtonLabel();
        SettingsMenu.PlacementTarget = SettingsButton;
        SettingsMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        SettingsMenu.IsOpen = true;
    }

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        StartupService.SetEnabled(!StartupService.IsEnabled);
        UpdateStartupButtonLabel();
    }

    private void UpdateSyncFolderButtonLabel()
    {
        var settings = _settingsStore.Load();
        var synced = !string.IsNullOrEmpty(settings.DataFolderPath);
        SyncFolderItem.IsChecked = synced;
        SyncFolderItem.ToolTip = synced
            ? $"Syncing through {settings.DataFolderPath}. Click to change it."
            : "Keep projects, tasks and history in a folder you sync across devices";
    }

    private void SyncFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to sync Projects & session history through" };
        if (dlg.ShowDialog() != true) return;

        var chosen = dlg.FolderName;
        var hasExistingSyncedData = File.Exists(System.IO.Path.Combine(chosen, "projects.json"))
            || File.Exists(System.IO.Path.Combine(chosen, "sessions.json"));

        if (!hasExistingSyncedData)
        {
            // First time pointing here: bring existing data along so nothing's lost.
            foreach (var fileName in DataPaths.SyncedFiles)
            {
                var source = System.IO.Path.Combine(DataPaths.SyncDir, fileName);
                var dest = System.IO.Path.Combine(chosen, fileName);
                if (File.Exists(source) && !File.Exists(dest))
                    File.Copy(source, dest);
            }
        }

        var settings = _settingsStore.Load();
        settings.DataFolderPath = chosen;
        _settingsStore.Save(settings);
        UpdateSyncFolderButtonLabel();

        var restart = MessageBox.Show(
            hasExistingSyncedData
                ? "Found existing BijouHub data in this folder — it'll be used from now on.\n\nRestart now to apply?"
                : "Your projects and session history have been copied into this folder, and BijouHub will read/write there from now on.\n\nRestart now to apply?",
            "Sync Folder", MessageBoxButton.YesNo, MessageBoxImage.Information);

        if (restart != MessageBoxResult.Yes) return;

        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
            System.Diagnostics.Process.Start(exePath);
        App.Quitting = true;
        Application.Current.Shutdown();
    }

    // ---------- Zoom ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _fullscreen && Keyboard.FocusedElement is not System.Windows.Controls.TextBox)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
            HomePanel.Visibility == Visibility.Visible && GoalScopeTabs.Visibility == Visibility.Visible)
        {
            CycleGoalScope(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control) return;

        if (e.Key is Key.OemPlus or Key.Add)
        {
            SetZoom(AppScaleTransform.ScaleX + 0.1);
            e.Handled = true;
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            SetZoom(AppScaleTransform.ScaleX - 0.1);
            e.Handled = true;
        }
        else if (e.Key == Key.D0)
        {
            SetZoom(1.0);
            e.Handled = true;
        }
    }

    private void SetZoom(double scale)
    {
        scale = Math.Clamp(scale, 0.7, 1.6);
        AppScaleTransform.ScaleX = scale;
        AppScaleTransform.ScaleY = scale;
    }

    // ---------- Freeform notes (rich text) ----------

    private void NotesBold_Click(object sender, RoutedEventArgs e) => EditingCommands.ToggleBold.Execute(null, NotesRichBox);
    private void NotesItalic_Click(object sender, RoutedEventArgs e) => EditingCommands.ToggleItalic.Execute(null, NotesRichBox);
    private void NotesBullet_Click(object sender, RoutedEventArgs e) => EditingCommands.ToggleBullets.Execute(null, NotesRichBox);

    private void NotesHeading_Click(object sender, RoutedEventArgs e)
    {
        var selection = NotesRichBox.Selection;
        var target = !selection.IsEmpty
            ? (System.Windows.Documents.TextRange)selection
            : GetCaretParagraphRange();
        if (target == null) return;

        bool isHeading = Equals(target.GetPropertyValue(TextElement.FontSizeProperty), 20.0);
        target.ApplyPropertyValue(TextElement.FontSizeProperty, isHeading ? 14.0 : 20.0);
        target.ApplyPropertyValue(TextElement.FontWeightProperty, isHeading ? FontWeights.Normal : FontWeights.Bold);
        NotesRichBox.Focus();
    }

    private System.Windows.Documents.TextRange? GetCaretParagraphRange()
    {
        var para = NotesRichBox.CaretPosition.Paragraph;
        return para == null ? null : new System.Windows.Documents.TextRange(para.ContentStart, para.ContentEnd);
    }

    private void NotesChecklist_Click(object sender, RoutedEventArgs e)
    {
        var para = NotesRichBox.CaretPosition.Paragraph ?? NotesRichBox.Document.Blocks.LastBlock as Paragraph;
        if (para == null) return;

        if (para.Inlines.FirstInline is InlineUIContainer { Child: Border })
        {
            NotesRichBox.Focus();
            return; // line already has a checklist marker
        }

        var container = new InlineUIContainer(CreateChecklistMarker(false));
        if (para.Inlines.FirstInline != null)
            para.Inlines.InsertBefore(para.Inlines.FirstInline, container);
        else
            para.Inlines.Add(container);

        NotesRichBox.Focus();
    }

    private Border CreateChecklistMarker(bool isChecked)
    {
        var border = new Border
        {
            Uid = "checklist-marker",
            Width = 18,
            Height = 18,
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(0, 0, 6, -3),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new System.Windows.Media.ScaleTransform(1, 1)
        };
        border.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        ApplyChecklistMarkerVisual(border, isChecked);
        return border;
    }

    private void ApplyChecklistMarkerVisual(Border border, bool isChecked)
    {
        var accent = (System.Windows.Media.Color)Application.Current.Resources["AccentColor"];
        border.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(isChecked ? (byte)0x55 : (byte)0x1A, accent.R, accent.G, accent.B));
        border.Effect = ThemeService.IsClassicChrome(ThemeService.CurrentThemeName)
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = accent,
                BlurRadius = isChecked ? 10 : 5,
                ShadowDepth = 0,
                Opacity = isChecked ? 0.85 : 0.4
            }
            : null;
        System.Windows.Shapes.Path? check = isChecked
            ? new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse("M2,7 L7,12 L15,2"),
                StrokeThickness = 2.2,
                StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
                Width = 15,
                Height = 12,
                Stretch = System.Windows.Media.Stretch.Uniform
            }
            : null;
        check?.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        border.Child = check;
    }

    private void NotesRichBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(NotesRichBox);

        foreach (var block in NotesRichBox.Document.Blocks)
        {
            if (block is not Paragraph para) continue;
            foreach (var inline in para.Inlines)
            {
                if (inline is not InlineUIContainer { Child: Border { Uid: "checklist-marker" } border } container)
                    continue;

                var topLeft = border.TranslatePoint(new Point(0, 0), NotesRichBox);
                var rect = new Rect(topLeft, new Size(border.ActualWidth, border.ActualHeight));
                if (!rect.Contains(point)) continue;

                var newChecked = border.Child is not System.Windows.Shapes.Path;
                ApplyChecklistMarkerVisual(border, newChecked);
                PopAnimate(border);
                StyleChecklistLineFrom(container.ElementEnd, newChecked);
                e.Handled = true;
                return;
            }
        }
    }

    private static void StyleChecklistLineFrom(TextPointer afterMarker, bool complete)
    {
        var para = afterMarker.Paragraph;
        if (para == null) return;

        var muted = (System.Windows.Media.Brush)Application.Current.Resources["MutedTextBrush"];
        var normal = (System.Windows.Media.Brush)Application.Current.Resources["TextBrush"];

        var lineRange = new TextRange(afterMarker, para.ContentEnd);
        lineRange.ApplyPropertyValue(TextElement.ForegroundProperty, complete ? muted : normal);
        lineRange.ApplyPropertyValue(Inline.TextDecorationsProperty,
            complete ? TextDecorations.Strikethrough : new TextDecorationCollection());
    }

    private void NotesFontSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NotesFontSizeCombo.SelectedItem is not int size) return;
        NotesRichBox.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, (double)size);
        NotesRichBox.Focus();
    }

    private void NotesFontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NotesFontFamilyCombo.SelectedItem is not string family) return;
        NotesRichBox.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, new System.Windows.Media.FontFamily(family));
        NotesRichBox.Focus();
    }

    private void OpenKeybinds_Click(object sender, RoutedEventArgs e)
    {
        var win = new KeybindsWindow(_keybindStore) { Owner = DialogOwner };
        win.KeybindsChanged += ApplyNoteKeybinds;
        win.ShowDialog();
    }

    private void OpenTheme_Click(object sender, RoutedEventArgs e)
    {
        var win = new ThemeWindow(_settingsStore) { Owner = DialogOwner };
        win.ShowDialog();
    }

    // Theme-dependent visuals that can't follow a theme swap on their own: note text colors
    // (see RefreshNoteColors) and the classic-chrome animations — the pulsing timer glow and
    // the scrolling hazard-stripe progress fill (everything else keys off resources the
    // active control-template set defines). Called at startup and on every theme change.
    public void RefreshThemeChrome()
    {
        RefreshNoteColors();
        ShowBoard(); // status colors come through a converter, so re-resolve them for the new theme

        if (!ThemeService.IsClassicChrome(ThemeService.CurrentThemeName))
        {
            TimerDisplay.SetResourceReference(EffectProperty, "TimerGlow");
            ProjectProgressFill.SetResourceReference(Border.BackgroundProperty, "ProgressFillBrush");
            return;
        }

        SetupAnimatedProgressFill();

        var accent = (System.Windows.Media.Color)Application.Current.Resources["AccentColor"];
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = accent, BlurRadius = 24, ShadowDepth = 0, Opacity = 0.35 };
        TimerDisplay.Effect = glow;
        var pulse = new DoubleAnimation(0.35, 0.8, TimeSpan.FromSeconds(1.6))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, pulse);
    }

    private void ApplyNoteKeybinds()
    {
        NotesRichBox.InputBindings.Clear();
        NotesRichBox.CommandBindings.Clear();

        AddBind("Bold", (s, _) => NotesBold_Click(s!, new RoutedEventArgs()));
        AddBind("Italic", (s, _) => NotesItalic_Click(s!, new RoutedEventArgs()));
        AddBind("Heading", (s, _) => NotesHeading_Click(s!, new RoutedEventArgs()));
        AddBind("BulletList", (s, _) => NotesBullet_Click(s!, new RoutedEventArgs()));
        AddBind("Checklist", (s, _) => NotesChecklist_Click(s!, new RoutedEventArgs()));

        void AddBind(string action, ExecutedRoutedEventHandler handler)
        {
            var gesture = KeybindStore.ParseGesture(_keybindStore.Get(action));
            if (gesture == null) return;
            var cmd = new RoutedCommand();
            NotesRichBox.CommandBindings.Add(new CommandBinding(cmd, handler));
            NotesRichBox.InputBindings.Add(new KeyBinding(cmd, gesture));
        }
    }
}
