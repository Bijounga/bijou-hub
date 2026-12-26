using System.IO;
using System.Text.Json;

namespace BijouHub.Services;

public class AppSettings
{
    public double ZoomLevel { get; set; } = 1.0;

    // Null/empty means "use the default local folder". When set, points at a folder
    // the user syncs across devices (Dropbox, Google Drive, OneDrive, iCloud Drive, ...)
    // so Projects and session history follow them between machines.
    public string? DataFolderPath { get; set; }

    public string ThemeName { get; set; } = "Dark";

    // Quick Launch on Home is folded shut (for this computer: the app tiles matter on one machine, not on another).
    public bool QuickLaunchHidden { get; set; }

    // The project's goals on the timer page are folded shut.
    public bool SessionGoalsHidden { get; set; }

    // Home's fold-away sections, by name: true is folded. One that isn't here is as it comes (folded).
    public Dictionary<string, bool> HomeFolds { get; set; } = new();

    // The calendar view last used ("Day", "Week", "Month", "Timeline"), so it opens there again.
    public string CalendarView { get; set; } = "Day";

    // The tasks beside the day on the calendar (to drag onto it) are put away.
    public bool PlanTrayHidden { get; set; }

    // A quiet card when a block on the calendar starts.
    public bool BlockReminders { get; set; } = true;

    // Session music plays the work (or break) playlists in random order instead of the list's.
    public bool ShuffleWorkMusic { get; set; }
    public bool ShuffleBreakMusic { get; set; }

    // The home goal list's selected tab (a Google Tasks list group, or "*" for all).
    public string GoalScope { get; set; } = "EDITING";

    // How much to work each day, for the ring on Home and the Daily Target key. Null: no target.
    public int? DailyTargetMinutes { get; set; }

    // Closing the window hides it to the notification area instead, so the Stream Deck keys
    // keep working.
    public bool KeepRunningWhenClosed { get; set; }

    // BijouHub comes up on planning the day when the PC starts (or wakes after a night asleep), instead of
    // starting hidden. The day it last came up by itself, and the day that was waved away.
    public bool OpenOnMyDay { get; set; } = true;
    public string? DayAskedOn { get; set; }
    public string? DaySkippedOn { get; set; }

    // Finished tasks are shown (under the list) rather than tucked away.
    public bool ShowCompletedGoals { get; set; }

    // Sidebar channel sections folded shut (channel ids; "" is the No channel section).
    public List<string> CollapsedChannels { get; set; } = new();

    // The Home board is showing just this channel ("" for all, "none" for projects without one).
    public string BoardChannelFilter { get; set; } = "";

    // Elgato Key Light address ("192.168.1.40", optionally with :port); null when none is set up.
    public string? KeyLightAddress { get; set; }

    // Switch the light off again when the session that lit it ends.
    public bool KeyLightOffWhenDone { get; set; } = true;

    // Widgets float above other windows. Off (the default): they sit on the desktop, behind everything,
    // and come forward only while you're using one.
    public bool WidgetsOnTop { get; set; }

    public WidgetSettings TaskWidget { get; set; } = new();
    public WidgetSettings TimerWidget { get; set; } = new();
    public WidgetSettings NotesWidget { get; set; } = new();

    // Notes: the tabs that were added (see Services.NotesBook for what they're called), the same on Home and in the
    // notes widget, and the one the widget was left on.
    public List<string> NoteTabs { get; set; } = new();
    public string? NotesWidgetTab { get; set; }

    // What the start-timer widget last had picked (project id, mode id, minutes; 0 for open-ended).
    public string? WidgetProjectId { get; set; }
    public string? WidgetModeId { get; set; }
    public int WidgetMinutes { get; set; }

    // The one-time "still running in the hidden icons" notice has been shown.
    public bool TrayHintShown { get; set; }

    // How the timer looks on the focus screen: size, font and color, kept between sessions.
    public FocusLook FocusLook { get; set; } = new();

    // After a session ends, a short summary of what got done (the Wins screen).
    public bool ShowWins { get; set; } = true;

    // During a session, ask "still on it?" after a few minutes in a distracting app or site.
    public bool DriftNudge { get; set; } = true;

    // Things the nudge was told aren't distractions (an app name or a word in a window title).
    public List<string> DriftIgnored { get; set; } = new();

    // The monitor the focus screen was last put on ("x,y,WxH" of the monitor), so it comes back there.
    public string? FocusScreen { get; set; }
}

// The focus screen's timer look. Font and Color are null for "whatever the theme says".
public class FocusLook
{
    public const double MinScale = 0.25, MaxScale = 3.0;

    public double Scale { get; set; } = 1.0;
    public string? Font { get; set; }
    public string? Color { get; set; }

    // One notch bigger (direction 1) or smaller (-1).
    public static double Step(double scale, int direction) =>
        Math.Round(Math.Clamp(direction > 0 ? scale * 1.15 : scale / 1.15, MinScale, MaxScale), 2);

    // The colors offered for the timer, besides the theme's own.
    public static readonly (string Name, string Hex)[] Colors =
    {
        ("White", "#F2F4F7"), ("Soft grey", "#8C96A3"), ("Cyan", "#33E1FF"), ("Teal", "#3FB5AA"),
        ("Green", "#5CD68A"), ("Amber", "#FFB454"), ("Orange", "#FF8A4C"), ("Red", "#FF6B6B"),
        ("Pink", "#FF7AB6"), ("Violet", "#A78BFA")
    };
}

// A desktop widget (the task list, the start-timer): whether it comes back when BijouHub starts, and
// where the user left it (screen pixels for the position; the size in the window's own units), so a
// widget kept on a second monitor is there again next time. Per computer: this file isn't synced.
public class WidgetSettings
{
    public bool ShowAtStartup { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }

    // How big its text is (1 is as designed).
    public double TextSize { get; set; } = 1;
}

public class AppSettingsStore
{
    private static string? _known; // the settings as last read or saved, for when the file is busy for a moment
    private readonly string _filePath;

    public AppSettingsStore()
    {
        var dir = DataPaths.LocalDir;
        _filePath = System.IO.Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        var json = SyncedFile.Read(_filePath) ?? _known;
        if (string.IsNullOrWhiteSpace(json)) return new AppSettings();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            _known = json;
            return settings;
        }
        catch (JsonException)
        {
            if (_known == null)
            {
                SyncedFile.KeepDamaged(_filePath);
                _known = "{}";
            }
            return JsonSerializer.Deserialize<AppSettings>(_known)!;
        }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        AtomicFile.WriteAllText(_filePath, json);
        _known = json;
    }
}
