using BijouHub.Models;

namespace BijouHub.Services;

public enum Energy { Low, Normal, High }

// One thing that could be done today: a task that's on a list, the next step of a video, what was noted down to do
// next, or something just typed in.
public sealed class Pick
{
    public required string Key { get; init; }
    public required string Text { get; init; }
    public DailyGoal? Task { get; init; }
    public Project? Project { get; init; }
    public string? Why { get; set; }
    public bool Late { get; init; }   // past due
    public bool Typed { get; init; }
    public int Minutes { get; set; }
    public int Rank { get; init; }    // the lower, the sooner it's suggested
    public bool Mine { get; init; }   // on My Day already: picked, not suggested
    public bool Picked { get; set; }  // ticked while planning
}

// A stretch of the day as it's laid out: something from the plan, or something that was on the calendar already.
public sealed record PlanSlot(DateTime Start, DateTime End, Pick? Pick, CalendarEvent? Event);

// The day, worked out from what's open: what's worth doing in the time there is, and when. Everything here is a
// suggestion: the page shows it with a way to change each part before any of it is saved.
public static class MorningPlan
{
    public const int Breather = 15;
    private const int Step = 15;

    // How long to work, as offered.
    public static readonly int[] Lengths = { 30, 60, 120, 180, 240, 360, 480 };

    // A sitting on a video, and one on anything else.
    public static (int Video, int Other) Sitting(Energy energy) => energy switch { Energy.Low => (30, 15), Energy.High => (90, 30), _ => (60, 30) };

    // Everything that could go on today, the best first. `leads` are the videos to put first, the best first. `pace` is
    // how much a task still wants today, if it has a daily pace.
    public static List<Pick> Candidates(IReadOnlyList<DailyGoal> goals, IReadOnlyList<Project> projects, IReadOnlyList<Project> leads,
        IReadOnlyList<CalendarEvent> events, Func<DailyGoal, int?> pace, DateTime now, Energy energy)
    {
        var today = DueText.Key(now);
        var (video, other) = Sitting(energy);
        var lead = leads.FirstOrDefault(p => goals.Any(g => !g.Done && g.ProjectId == p.Id) || NextOf(p) != null);
        // What has its time later today already isn't offered again.
        var placed = events.Where(e => e.Start.Date == now.Date && e.End > now && e.TaskKey != null).Select(e => e.TaskKey!).ToHashSet();
        var picks = new List<Pick>();

        foreach (var goal in goals.Where(g => !g.Done && !g.IsPlannedAfter(today) && !placed.Contains(g.StableKey)))
        {
            if (goal.DueAt is { } at && at.Date == now.Date && at >= now) continue; // it has its own time later today
            var project = projects.FirstOrDefault(p => p.Id == goal.ProjectId);
            var gone = goal.DueAt is { } then && then.Date == now.Date; // due earlier today
            var late = gone || goal.Due != null && string.CompareOrdinal(goal.Due, today) < 0;
            var left = pace(goal);
            var mine = MyDay.Has(goal, today);
            var before = goal.MyDay != null && string.CompareOrdinal(goal.MyDay, today) < 0;
            picks.Add(new Pick
            {
                Key = goal.StableKey, Text = goal.Text, Task = goal, Project = project, Late = late, Mine = mine,
                Rank = late ? 0 : mine ? 1 : left != null ? 2 : before ? 4 : goal.Starred ? 5 : project != null && project == lead ? 6 : 8,
                Why = gone ? $"Was due at {goal.DueAt:h:mm tt}"
                    : late ? $"Was due {DueText.DayInSentence(DueText.Day(goal.Due)!.Value, now.Date)}"
                    : goal.Due == today ? "Due today"
                    : mine ? null
                    : left != null ? $"Daily pace, {DurationText.Format(left.Value)} left"
                    : before ? "Left from " + DueText.DayInSentence(DueText.Day(goal.MyDay) ?? now.Date, now.Date)
                    : goal.Starred ? "Starred" : null,
                Minutes = Snap(left ?? (project != null ? video : other))
            });
        }

        foreach (var project in projects)
        {
            bool Listed(string text) => goals.Any(g => g.ProjectId == project.Id && Steps.Same(g.Text, text));
            var first = project == lead;
            var said = project.NoteNext();
            if (said is { } note && !Listed(note.Text) && Steps.Open(project).All(s => !Steps.Same(s.Step.Name, note.Text)))
            {
                picks.Add(new Pick
                {
                    Key = "note:" + project.Id, Text = note.Text, Project = project, Minutes = video, Rank = first ? 3 : 7,
                    Why = "Your note from " + DueText.DayInSentence(note.When.Date, now.Date)
                });
            }
            else said = null;

            var open = Steps.Open(project);
            var parts = open.Select(s => s.Part).Distinct().Count();
            for (var i = 0; i < open.Count; i++)
            {
                var (step, part) = open[i];
                var text = Steps.Text(project, step);
                if (Listed(text) || picks.Any(p => p.Project == project && Steps.Same(p.Text, text))) continue;
                var next = said == null && i == 0;
                picks.Add(new Pick
                {
                    Key = "step:" + step.Id, Text = text, Project = project, Minutes = video,
                    Rank = first ? (next ? 3 : i < Math.Max(2, parts) ? 6 : 9) : i == 0 ? 7 : 9,
                    Why = i >= parts ? null : part == null || text.StartsWith(part.Name.Trim(), StringComparison.OrdinalIgnoreCase) ? "Next step" : "Next in " + part.Name.Trim()
                });
            }
        }
        return picks.OrderBy(p => p.Rank).ToList(); // in the order they came, within a rank
    }

    // What to do with `minutes`: what's picked already, then the best of the rest for as long as it lasts. One small thing
    // that isn't a video gets in beside the videos, so those don't pile up either.
    public static List<Pick> Choose(IReadOnlyList<Pick> candidates, int minutes, Energy energy, int already = 0)
    {
        var most = energy switch { Energy.Low => 3, Energy.High => 6, _ => 5 };
        var plan = candidates.Where(p => p.Mine || p.Typed || p.Picked).ToList();
        // More than there's time for: the long ones get shorter, down to half an hour, from the last one back.
        for (var i = plan.Count - 1; i >= 0; i--)
        {
            var over = already + plan.Sum(p => p.Minutes) - minutes;
            if (over > 0 && plan[i].Minutes > 30) plan[i].Minutes = Math.Max(30, Snap(plan[i].Minutes - over, down: true));
        }
        var used = already + plan.Sum(p => p.Minutes);
        var small = candidates.FirstOrDefault(p => p.Rank == 8 && p.Project == null);

        bool Take(Pick pick)
        {
            if (plan.Contains(pick) || plan.Count >= most) return false;
            // The first thing always gets in, cut to the time there is.
            if (used + pick.Minutes > minutes)
            {
                var room = Snap(minutes - used, down: true);
                if (room < Math.Min(pick.Minutes, 30)) return false;
                pick.Minutes = room;
            }
            plan.Add(pick);
            used += pick.Minutes;
            return true;
        }

        foreach (var pick in candidates.Where(p => p.Rank <= 5)) Take(pick);
        if (small != null && plan.Any(p => p.Project != null) && plan.All(p => p.Project != null)) Take(small);
        foreach (var pick in candidates.Where(p => p.Rank is > 5 and < 9)) Take(pick);
        foreach (var pick in candidates.Where(p => p.Rank == 9 && p.Project != null && plan.Any(q => q.Project == p.Project))) Take(pick);

        // What's late first. On a slow day the short ones come next, to get going; otherwise it's the order above.
        return energy == Energy.Low
            ? plan.OrderBy(p => p.Late ? 0 : 1).ThenBy(p => p.Minutes).ToList()
            : plan.OrderBy(p => p.Late ? 0 : 1).ToList();
    }

    // When each thing is, from `from` on, around what's on the calendar, with a breather after each. A short one
    // may go in a gap before something fixed. `left` gets what the day has no room for.
    public static List<PlanSlot> LayOut(IEnumerable<Pick> plan, IReadOnlyList<CalendarEvent> events, DateTime from, List<Pick> left)
    {
        var fixedToday = events.Where(e => e.Start.Date == from.Date).ToList();
        var taken = fixedToday.ToList();
        var slots = new List<PlanSlot>();
        foreach (var pick in plan)
        {
            if (DayPlanner.NextFree(taken, from, pick.Minutes) is not { } slot || (slot.End - slot.Start).TotalMinutes < pick.Minutes)
            {
                left.Add(pick);
                continue;
            }
            slots.Add(new PlanSlot(slot.Start, slot.End, pick, null));
            taken.Add(new CalendarEvent { Start = slot.Start.AddMinutes(-Breather), End = slot.End.AddMinutes(Breather) });
        }
        return slots.Concat(fixedToday.Select(e => new PlanSlot(e.Start, e.End, null, e))).OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
    }

    // How long a day like this one usually is: the middle one of the same weekdays lately, or of any day when there
    // are too few of those. Null when there's nothing to go by.
    public static (int Minutes, bool SameWeekday)? Usual(IEnumerable<SessionRecord> sessions, DateTime day)
    {
        var days = sessions.Where(s => s.StartTime.Date < day.Date && s.StartTime.Date >= day.Date.AddDays(-70)).GroupBy(s => s.StartTime.Date)
            .Select(g => (Day: g.Key, Minutes: g.Sum(s => s.ActiveSeconds) / 60)).Where(d => d.Minutes >= 10).ToList();
        var same = days.Where(d => d.Day.DayOfWeek == day.DayOfWeek).ToList();
        var from = same.Count >= 3 ? same : days;
        if (from.Count < 3) return null;
        var middle = from.Select(d => d.Minutes).Order().ElementAt((from.Count - 1) / 2);
        return (Math.Max(Step, (int)Math.Round(middle / (double)Step) * Step), same.Count >= 3);
    }

    public static int Nearest(int minutes, IReadOnlyList<int> lengths) => lengths.MinBy(l => Math.Abs(l - minutes));

    private static string? NextOf(Project project) => project.NoteNext()?.Text ?? Steps.Open(project).Select(s => s.Step.Name).FirstOrDefault();

    private static int Snap(int minutes, bool down = false) =>
        down ? minutes / Step * Step : Math.Clamp((int)Math.Ceiling(minutes / (double)Step) * Step, Step, 240);
}
