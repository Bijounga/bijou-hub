using System.Globalization;
using BijouHub.Models;

namespace BijouHub.Services;

public enum NextUpKind { Block, Task, Project, Nothing }

// The one thing Home points at. `Detail` is the line under it, `Then` what comes after.
public sealed record NextUp(
    NextUpKind Kind, string Title, string? Detail = null, DailyGoal? Task = null, Project? Project = null,
    CalendarEvent? Block = null, string? Then = null, bool DayDone = false)
{
    // How long a session started from here should run: to the end of the block, or open-ended.
    public int? Minutes(DateTime now) => Block == null ? null : Math.Max(5, (int)Math.Ceiling((Block.End - now).TotalMinutes));

    // Time set aside for right now wins. Then the first task on My Day, in the order they're listed; one with
    // its own time later today waits for it while there's another to do. With nothing picked, the next step
    // of a video: the first of `leads` that has one (the main ones, if the caller has no better idea). With
    // nothing there either, it says so.
    public static NextUp Pick(IReadOnlyList<DailyGoal> goals, IReadOnlyList<CalendarEvent> events, IReadOnlyList<Project> projects, DateTime now,
        IEnumerable<Project>? leads = null)
    {
        var today = DueText.Key(now);
        DailyGoal? TaskFor(string? key) => key == null ? null : goals.FirstOrDefault(g => g.StableKey == key);
        Project? ProjectFor(string? id) => id == null ? null : projects.FirstOrDefault(p => p.Id == id);
        bool Finished(CalendarEvent e) => TaskFor(e.TaskKey) is { Done: true };

        var open = events.Where(e => !Finished(e)).ToList();
        var next = DayPlanner.Next(open, now);
        var then = next == null ? null : $"{Clock(next.Start)}  {Name(next)}";

        if (DayPlanner.Current(open, now) is { } current)
        {
            var project = ProjectFor(current.ProjectId);
            return new NextUp(NextUpKind.Block, Name(current), Join($"Until {Clock(current.End)}", project?.Name),
                TaskFor(current.TaskKey), project, current, then);
        }

        DateTime? Planned(DailyGoal g) => open.Where(e => e.TaskKey == g.StableKey && e.Start > now && e.Start.Date == now.Date).Select(e => (DateTime?)e.Start).Min();
        var mine = goals.Where(g => !g.Done && MyDay.Has(g, today)).Select(g => (Task: g, At: Planned(g) ?? (g.DueAt is { } due && due > now && due.Date == now.Date ? due : null))).ToList();
        if (mine.Count > 0)
        {
            var (task, _) = mine.FirstOrDefault(m => m.At == null) is { Task: not null } free ? free : mine.MinBy(m => m.At);
            var project = ProjectFor(task.ProjectId);
            var after = DayPlanner.Next(open.Where(e => e.TaskKey != task.StableKey).ToList(), now); // its own time isn't what comes after it
            return new NextUp(NextUpKind.Task, task.Text,
                Join(project?.Name ?? task.ProjectName, DueText.Chip(task, now.Date, now).Text, Planned(task) is { } start ? $"Planned for {Clock(start)}" : null),
                task, project, null, after == null ? null : $"{Clock(after.Start)}  {Name(after)}");
        }

        var (done, _) = MyDay.Progress(goals, today);
        foreach (var project in leads ?? projects.Where(p => p.IsMain))
            if ((project.NoteNext()?.Text ?? project.NextIncompleteGoal()?.Name) is { Length: > 0 } step)
                return new NextUp(NextUpKind.Project, step, project.Name, null, project, null, then, done > 0);

        return new NextUp(NextUpKind.Nothing, done > 0 ? "That's everything for today" : "Pick one thing for today",
            null, Then: then, DayDone: done > 0);
    }

    private static string Name(CalendarEvent e) => e.Title.Length == 0 ? "(No title)" : e.Title;
    private static string Clock(DateTime time) => time.ToString("h:mm tt", CultureInfo.InvariantCulture);
    private static string? Join(params string?[] parts) =>
        string.Join("  ·  ", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : null;
}
