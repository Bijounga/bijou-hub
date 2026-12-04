using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// The lists the chips switch between, shared by the Tasks tab and the widget.
public static class TaskLists
{
    public static readonly (string Scope, string Label)[] Scopes =
        { ("*", "All"), (GoogleGoalsSync.EditingGroup, "Editing"), ("LIFE", "Life"), ("STUDY", "Study"), ("", "Other") };

    private static bool In(DailyGoal task, string scope) => scope == "*" || GoogleGoalsSync.GroupOf(task) == scope;

    // Still to do, and not planned for a later day.
    public static IEnumerable<DailyGoal> Open(this PhoneData data, string scope)
    {
        var today = DailyPlanStore.Key(DateTime.Today);
        return data.Tasks.Where(t => !t.Done && !t.IsPlannedAfter(today) && In(t, scope));
    }

    public static IEnumerable<DailyGoal> DoneToday(this PhoneData data, string scope) =>
        data.Tasks.Where(t => t.Done && t.CompletedAt?.Date == DateTime.Today && In(t, scope)).OrderByDescending(t => t.CompletedAt);
}
