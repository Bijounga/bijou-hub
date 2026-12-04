using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

// One thing done on the phone: a note or goal added to a project, or a goal ticked.
public class PhoneChange
{
    public const string Note = "note";
    public const string NewGoal = "goal";
    public const string Tick = "tick";

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Kind { get; set; } = Note;
    public string ProjectId { get; set; } = "";
    public string? GoalId { get; set; }
    public string? Text { get; set; }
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
    public static bool Apply(IEnumerable<Project> projects, PhoneChange change)
    {
        var project = projects.FirstOrDefault(p => p.Id == change.ProjectId);
        if (project == null) return false;

        var text = change.Text?.Trim() ?? "";
        switch (change.Kind)
        {
            case PhoneChange.Note:
                if (text.Length > 0 && !project.Notes.Any(n => n.Timestamp == change.When && n.Text == text))
                    project.Notes.Add(new ProjectNote { Timestamp = change.When, Text = text });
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

    // Folds the waiting files into the projects. `save` runs before any file is deleted, so a change
    // is never only in memory. Returns the projects that changed.
    public static List<Project> TakeFrom(string syncFolder, IReadOnlyCollection<Project> projects, Action save)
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
            if (!Apply(projects, change)) continue;
            taken.Add(file);
            var project = projects.First(p => p.Id == change.ProjectId);
            if (!changed.Contains(project)) changed.Add(project);
        }
        if (taken.Count == 0) return changed;

        save();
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
