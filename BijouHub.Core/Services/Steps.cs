using BijouHub.Models;

namespace BijouHub.Services;

// The steps of a video as things to do on a day. A step that's put on a day becomes a task with the step's words;
// those words (and the video) are what ties the two together, so ticking the task ticks the step, whichever
// computer or phone it's ticked on.
public static class Steps
{
    // The open steps in the order to do them. A video worked on in several parts at once offers the next of each part
    // first, then the ones after those.
    public static List<(Goal Step, Goal? Part)> Open(Project project)
    {
        var parts = project.Goals.Select(top => Leaves(top).Where(s => !s.IsComplete && s.Name.Trim().Length > 0)
            .Select(s => (Step: s, Part: s == top ? null : top)).ToList()).ToList();
        var open = new List<(Goal, Goal?)>();
        for (var i = 0; parts.Any(p => p.Count > i); i++)
            open.AddRange(parts.Where(p => p.Count > i).Select(p => (p[i].Step, (Goal?)p[i].Part)));
        return open;
    }

    public static (int Done, int Total) Progress(Project project)
    {
        var all = All(project).ToList();
        return (all.Count(s => s.Step.IsComplete), all.Count);
    }

    // What a step is called as a task: its name, with the part it belongs to when another step has the same one.
    public static string Text(Project project, Goal step)
    {
        var name = step.Name.Trim();
        var all = All(project).ToList();
        var part = all.FirstOrDefault(s => s.Step == step).Part;
        return part != null && all.Count(s => Same(s.Step.Name, name)) > 1 ? $"{part.Name.Trim()}: {name}" : name;
    }

    // The step a task stands for, if there is one.
    public static Goal? For(DailyGoal task, Project project) =>
        All(project).Select(s => s.Step).FirstOrDefault(s => s.Name.Trim().Length > 0 && Same(Text(project, s), task.Text));

    public static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(Goal Step, Goal? Part)> All(Project project) =>
        project.Goals.SelectMany(top => Leaves(top).Select(s => (s, s == top ? null : (Goal?)top)));

    private static IEnumerable<Goal> Leaves(Goal goal) => goal.SubGoals.Count == 0 ? new[] { goal } : goal.SubGoals.SelectMany(Leaves);
}
