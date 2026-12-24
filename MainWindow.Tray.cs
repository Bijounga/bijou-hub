using System.Windows;
using System.Windows.Controls;
using BijouHub.Services;

namespace BijouHub;

// "Keep running in the background": closing the window hides BijouHub to the notification area
// (the hidden icons, like Discord) so Stream Deck keys keep working. Click the icon to bring it
// back; right-click for Quick Capture, the running session and Quit.
public partial class MainWindow
{
    private bool _keepRunning;
    private TrayIcon? _tray;
    private bool _startedInTray;

    private void InitTray()
    {
        _keepRunning = _settingsStore.Load().KeepRunningWhenClosed;
        UpdateKeepRunningButton();
        if (_keepRunning) ShowTrayIcon();
    }

    // BijouHub was started again while it was already running: bring up its window.
    public void ShowFromAnotherStart() => BringToFront();

    private void ShowTrayIcon()
    {
        if (_tray == null)
        {
            _tray = new TrayIcon();
            _tray.Clicked += BringToFront;
            _tray.MenuRequested += OpenTrayMenu;
        }
        _tray.Visible = true;
        UpdateTrayToolTip();
    }

    // Closing with the option on: out of the taskbar and into the tray.
    private void HideToTray()
    {
        ShowTrayIcon();
        Hide();

        var settings = _settingsStore.Load();
        if (settings.TrayHintShown) return;
        settings.TrayHintShown = true;
        _settingsStore.Save(settings);
        _tray!.ShowBalloon("BijouHub is still running", "It's in the hidden icons, so your Stream Deck keys keep working. Right-click it to quit.");
    }

    private void KeepRunning_Click(object sender, RoutedEventArgs e)
    {
        _keepRunning = !_keepRunning;
        var settings = _settingsStore.Load();
        settings.KeepRunningWhenClosed = _keepRunning;
        _settingsStore.Save(settings);
        UpdateKeepRunningButton();
        if (_keepRunning) ShowTrayIcon();
        else if (_tray != null) _tray.Visible = false;
    }

    private void UpdateKeepRunningButton()
    {
        KeepRunningItem.IsChecked = _keepRunning;
        KeepRunningItem.ToolTip = "Closing the window hides BijouHub in the hidden icons, so the Stream Deck keeps working";
    }

    // The hover text shows the running session, so a glance at the tray tells you the time.
    private void UpdateTrayToolTip()
    {
        if (_tray is not { Visible: true }) return;
        _tray.ToolTip = IsSessionActive
            ? $"BijouHub · {_activeProject?.Name ?? _activeMode?.Name} · {(_paused ? "paused" : TimerDisplay.Text)}"
            : "BijouHub";
    }

    private void OpenTrayMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("Open BijouHub", BringToFront);
        Add("Quick capture", ShowQuickCapture);
        Add(_tasksPopout == null ? "Task list" : "Close task list", ToggleTasksPopout);
        Add(_timerWidgetWanted ? "Hide start-timer widget" : "Start-timer widget", () => SetTimerWidget(!_timerWidgetWanted));
        Add("Bring widgets to this screen", RecenterWidgets);
        Add("Widgets…", () => OpenWidgets_Click(this, new RoutedEventArgs()));
        if (IsSessionActive)
        {
            menu.Items.Add(new Separator());
            Add(_paused ? "Resume" : "Pause", TogglePause);
            Add("Finish session", () => FinishSession(askForNote: false));
        }
        menu.Items.Add(new Separator());
        Add("Quit BijouHub", QuitApp);

        _tray!.PrepareForMenu();
        menu.IsOpen = true;
    }

    // Launched at sign-in: no window, just the tray icon.
    public void StartInTray()
    {
        _startedInTray = true;
        ShowTrayIcon();
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => QuitApp();

    private async void QuitApp()
    {
        App.Quitting = true;
        CloseUndo(final: true);
        if (_googlePending > 0)
        {
            Hide(); // gone as far as the eye can see, while the last change to a task gets a moment to reach Google
            for (var i = 0; i < 40 && _googlePending > 0; i++) await Task.Delay(100);
        }
        Close();
    }
}
