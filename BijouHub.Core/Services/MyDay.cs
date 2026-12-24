using BijouHub.Models;

namespace BijouHub.Services;

// My Day: the few tasks picked for today, out of everything on the lists (Microsoft To Do's idea).
// It clears itself overnight. What's due today is on it without asking; the rest is offered as
// suggestions, the ones that matter first, so choosing takes a click instead of a decision.
public static class MyDay
{
    public static bool Has(DailyGoal goal, string today) =>
        goal.MyDay == today || (goal.Due == today && goal.NotMyDay != today);

    public static void Add(DailyGoal goal, string today)
    {
        goal.NotMyDay = null;
        goal.MyDay = today;
    }

    // Off My Day; the task itself stays on its list, with its date.
    public static void Remove(DailyGoal goal, string today)
    {
        goal.NotMyDay = goal.Due == today ? today : null;
        goal.MyDay = null;
    }

    public enum Reason { Overdue, Unfinished, Starred, None }

    public sealed record Suggestion(DailyGoal Goal, Reason Why);

    // Open tasks that could go on My Day, best first: past due, picked on an earlier day and not
    // finished, starred, then the rest in the order they're listed. Tasks dated later wait their turn.
    public static List<Suggestion> Suggest(IEnumerable<DailyGoal> goals, string today) =>
        goals.Where(g => !g.Done && !Has(g, today) && !g.IsPlannedAfter(today))
            .Select(g => new Suggestion(g, Why(g, today)))
            .OrderBy(s => s.Why)
            .ToList();

    private static Reason Why(DailyGoal goal, string today) =>
        goal.Due != null && string.CompareOrdinal(goal.Due, today) < 0 ? Reason.Overdue
        : goal.MyDay != null && string.CompareOrdinal(goal.MyDay, today) < 0 ? Reason.Unfinished
        : goal.Starred ? Reason.Starred
        : Reason.None;

    // How the day is going: everything finished today counts, picked beforehand or not.
    public static (int Done, int Total) Progress(IEnumerable<DailyGoal> goals, string today)
    {
        int done = 0, open = 0;
        foreach (var goal in goals)
        {
            if (goal.Done) done++;
            else if (Has(goal, today)) open++;
        }
        return (done, done + open);
    }
}
