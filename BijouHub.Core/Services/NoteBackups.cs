using System.IO;
using BijouHub.Models;

namespace BijouHub.Services;

// A copy of every note on this computer only, kept apart from the synced files: one file per note per day, the last
// 14 days.
public static class NoteBackups
{
    public static void Keep(Project project) => Keep(project.Name, project.Id[..Math.Min(8, project.Id.Length)], project.NotesPlainText);

    // `id` tells apart two with the same name.
    public static void Keep(string name, string id, string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return;
        try
        {
            var folder = Path.Combine(DataPaths.LocalDir, "note-backups");
            Directory.CreateDirectory(folder);
            var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var file = Path.Combine(folder, $"{DateTime.Today:yyyy-MM-dd} {safe} {id}.txt");
            if (File.Exists(file))
            {
                var before = File.ReadAllText(file);
                if (before == notes) return;
                // A good part of it is gone (typed over, say): what there was stays, in a file of its own.
                if (IsMuchLess(before, notes)) File.Move(file, Path.ChangeExtension(file, null) + $" until {DateTime.Now:HH.mm.ss}.txt", overwrite: true);
            }
            File.WriteAllText(file, notes);
            foreach (var old in Directory.GetFiles(folder, "*.txt").Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)))
                File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("Couldn't back up notes: " + e.Message);
        }
    }

    public static bool IsMuchLess(string before, string now)
    {
        var left = NoteText.Keys(now).ToHashSet();
        var all = NoteText.Keys(before).Sum(k => k.Length);
        var gone = NoteText.Keys(before).Where(k => !left.Contains(k)).Sum(k => k.Length);
        return gone > 80 && gone > all / 4;
    }
}
