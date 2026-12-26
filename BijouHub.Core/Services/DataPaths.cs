using System.IO;

namespace BijouHub.Services;

// Splits storage into two roots: LocalDir always lives under %APPDATA%\BijouHub and
// holds machine-specific things (settings, work modes and their local launch paths,
// quick-launch app shortcuts, keybinds) that can never mean the same thing on another
// device. SyncDir holds the portable stuff (projects, goals, session/time history) and
// can be redirected into a folder the user already syncs across devices (Dropbox,
// Google Drive, OneDrive, iCloud Drive, ...) so that data follows them machine to
// machine without BijouHub needing its own sync backend.
public static class DataPaths
{
    // BIJOUHUB_DATA_DIR relocates everything (settings included, so the sync folder too) —
    // lets a test instance run against a scratch folder without touching real data.
    public static string LocalDir { get; } = EnsureDir(
        Environment.GetEnvironmentVariable("BIJOUHUB_DATA_DIR") is { Length: > 0 } overrideDir
            ? overrideDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BijouHub"));

    // A chosen folder that isn't there is never made here: it's a cloud drive that's away for a moment, and an
    // empty one in its place would look like everything in it was gone.
    public static string SyncDir => new AppSettingsStore().Load().DataFolderPath is { } chosen && !string.IsNullOrWhiteSpace(chosen) ? chosen : EnsureDir(LocalDir);

    // Everything kept in SyncDir, for bringing it along when a sync folder is chosen the first time.
    public static readonly string[] SyncedFiles =
    {
        "projects.json", "channels.json", "events.json", "sessions.json", "daily.json", "paces.json", "playlists.json", "task-order.json", "notes.txt"
    };

    // Into a sync folder that's chosen for the first time, so nothing's left behind. What's there already stays.
    public static void BringAlong(string to)
    {
        var from = SyncDir;
        void Copy(string file)
        {
            var (source, target) = (Path.Combine(from, file), Path.Combine(to, file));
            if (File.Exists(source) && !File.Exists(target)) File.Copy(source, target);
        }

        foreach (var file in SyncedFiles) Copy(file);
        var topics = Path.Combine(from, TopicNotes.FolderName);
        if (!Directory.Exists(topics)) return;
        Directory.CreateDirectory(Path.Combine(to, TopicNotes.FolderName));
        foreach (var file in Directory.GetFiles(topics, "*.txt")) Copy(Path.Combine(TopicNotes.FolderName, Path.GetFileName(file)));
    }

    private static string EnsureDir(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
