using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

// One thing done on the phone: a line for a project's notes, a goal added or ticked, the notepad edited, or tasks dragged
// into a new order.
public class PhoneChange
{
    public const string Note = "note";
    public const string NewGoal = "goal";
    public const string Tick = "tick";
    public const string Pad = "pad";
    public const string Order = "order";

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Kind { get; set; } = Note;
    public string ProjectId { get; set; } = "";
    public string? GoalId { get; set; }
    public string? Text { get; set; }

    // Notepad edits: the notepad as the phone saw it before editing.
    public string? Base { get; set; }

    // Task order: DailyGoal.StableKey of the tasks, as arranged.
    public List<string>? Keys { get; set; }
    public bool Done { get; set; }
    public DateTime When { get; set; } = DateTime.Now;
}

// The phone never writes projects.json: the PC and Mac keep it in memory and save it whole, which
// would wipe the phone's edit. The phone drops each change as its own small file into the sync
// folder's phone-inbox, and the computer folds them in. Applying a change twice does nothing the
// second time.
public static class PhoneInbox
{
    public const string FolderName = "phone-inbox";

    // False when its project (or goal) isn't there, so the change is kept for later.
    // `appendNote` adds a line to a project's own notes (Windows keeps them formatted).
    public static bool Apply(IEnumerable<Project> projects, PhoneChange change, Action<Project, string>? appendNote = null)
    {
        var project = projects.FirstOrDefault(p => p.Id == change.ProjectId);
        if (project == null) return false;

        var text = change.Text?.Trim() ?? "";
        switch (change.Kind)
        {
            case PhoneChange.Note:
                if (text.Length > 0 && !Lines(project.NotesPlainText).Contains(text))
                    (appendNote ?? AppendPlain)(project, text);
                return true;

            case PhoneChange.NewGoal:
                // Weight 0: it shows and can be ticked without moving the percentage the user set up.
                if (text.Length > 0 && Find(project.Goals, change.Id) == null)
                    project.Goals.Add(new Goal { Id = change.Id, Name = text, Weight = 0 });
                return true;

            case PhoneChange.Tick:
                if (Find(project.Goals, change.GoalId) is not { } goal) return false;
                goal.IsComplete = change.Done;
                return true;

            default:
                return false;
        }
    }

    public static void AppendPlain(Project project, string line)
    {
        var notes = (project.NotesPlainText ?? "").TrimEnd('\r', '\n');
        project.NotesPlainText = notes.Length == 0 ? line : notes + "\n" + line;
        project.FreeformNotesXaml = null; // as when the Mac edits them: the plain text is the newer one
    }

    // The notepad after a phone edit. If nobody else touched it, it becomes what the phone wrote;
    // otherwise both are kept, the phone's below.
    public static string MergePad(string current, string? seen, string edited)
    {
        var (now, was, mine) = (Clean(current), Clean(seen), Clean(edited));
        if (now == was) return mine;
        if (mine.Length == 0 || HasLines(now, mine)) return now;
        // Only added to the end on the phone: just the addition goes on, not the whole pad again.
        if (mine.StartsWith(was + "\n", StringComparison.Ordinal)) mine = mine[was.Length..].Trim('\n');
        if (mine.Length == 0 || HasLines(now, mine)) return now;
        return now.Length == 0 ? mine : now + "\n\n" + mine;
    }

    // Whole lines only: "milk" isn't already there just because "oat milk" is.
    private static bool HasLines(string text, string block) => $"\n{text}\n".Contains($"\n{block}\n");

    private static string Clean(string? text) => (text ?? "").Replace("\r\n", "\n").TrimEnd();

    private static IEnumerable<string> Lines(string? text) => Clean(text).Split('\n').Select(l => l.Trim());

    // Folds the waiting files into the projects. `save` runs before any file is deleted, and says whether it's
    // saved, so a change is never only in memory. Returns the projects that changed.
    public static List<Project> TakeFrom(string syncFolder, IReadOnlyCollection<Project> projects, Func<bool> save,
        Action<Project, string>? appendNote = null)
    {
        var folder = Path.Combine(syncFolder, FolderName);
        if (!Directory.Exists(folder)) return new List<Project>();

        var waiting = new List<(string File, PhoneChange Change)>();
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<PhoneChange>(File.ReadAllText(file)) is { } change)
                    waiting.Add((file, change));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                // still arriving: next time
            }
        }

        // In the order they were made, so a tick follows the goal it ticks.
        var taken = new List<string>();
        var changed = new List<Project>();
        foreach (var (file, change) in waiting.OrderBy(w => w.Change.When))
        {
            if (change.Kind == PhoneChange.Pad)
            {
                var pad = Path.Combine(syncFolder, "notes.txt");
                if (SyncedFile.Read(pad) is not { } current) continue; // busy: next time
                AtomicFile.WriteAllText(pad, MergePad(current, change.Base, change.Text ?? ""));
                taken.Add(file);
                continue;
            }
            if (change.Kind == PhoneChange.Order)
            {
                TaskOrder.Save(syncFolder, change.Keys ?? new List<string>());
                taken.Add(file);
                continue;
            }
            if (!Apply(projects, change, appendNote)) continue;
            taken.Add(file);
            var project = projects.First(p => p.Id == change.ProjectId);
            if (!changed.Contains(project)) changed.Add(project);
        }
        if (taken.Count == 0) return changed;

        if (!save()) return changed; // the files stay: applying them again does nothing
        foreach (var file in taken)
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* applying it again does nothing */ }
        }
        return changed;
    }

    private static Goal? Find(IEnumerable<Goal> goals, string? id)
    {
        foreach (var goal in goals)
        {
            if (goal.Id == id) return goal;
            if (Find(goal.SubGoals, id) is { } sub) return sub;
        }
        return null;
    }
}
