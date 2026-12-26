using System.IO;

namespace BijouHub.Services;

// Notes on anything that isn't a project (an editing program, a class, groceries): a text file each in the sync folder's
// "notes" folder, called what the note is called.
public static class TopicNotes
{
    public const string FolderName = "notes";
    public const int LongestName = 40;

    private static readonly char[] NotInNames = "\\/:*?\"<>|".ToCharArray(); // Windows' list, on a Mac too: the files go both ways
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string PathOf(string name) => Path.Combine(DataPaths.SyncDir, FolderName, name + ".txt");

    // What they're called, or null when the folder can't be looked at right now: then it's still the ones there were.
    public static List<string>? Names()
    {
        try
        {
            var sync = DataPaths.SyncDir;
            var folder = Path.Combine(sync, FolderName);
            if (!Directory.Exists(folder)) return Directory.Exists(sync) ? new List<string>() : null;
            return Directory.EnumerateFiles(folder, "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A name as it can be kept, without what a file's name can't have. Null when nothing's left.
    public static string? Clean(string? typed)
    {
        var name = string.Concat((typed ?? "").Select(c => char.IsControl(c) || NotInNames.Contains(c) ? ' ' : c));
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > LongestName) name = name[..LongestName];
        name = name.Trim(' ', '.');
        if (name.Length == 0) return null;
        return Reserved.Contains(name.Split('.')[0]) ? name + " note" : name;
    }

    // The name, or "Name 2" and so on when there's one already.
    public static string Free(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        for (var n = 2; ; n++)
            if (!used.Contains($"{name} {n}")) return $"{name} {n}";
    }

    // Makes the folder too, but never the sync folder itself (see DataPaths.SyncDir).
    public static NotesStore Create(string name, string text = "")
    {
        if (!Directory.Exists(DataPaths.SyncDir)) throw new IOException("The sync folder isn't there right now.");
        Directory.CreateDirectory(Path.Combine(DataPaths.SyncDir, FolderName));
        var store = new NotesStore(PathOf(name));
        store.Save(text);
        return store;
    }
}
