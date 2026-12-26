using System.Text;
using BijouHub.Models;

namespace BijouHub.Services;

// Puts a day's plan together with the same day as another computer saved it (see Edits). With Google Tasks, the
// tasks themselves reach every computer from there; the file only brings what Google has no place for: what's on My
// Day, and the time a task is due.
public static class PlanNews
{
    // What's remembered here about a day, to tell what was changed here from what was changed elsewhere.
    public sealed class Known
    {
        public DailyPlan Start = new(); // as it last came out of the file
        public string? FromOld;         // the notes last taken from a version that doesn't count
        public readonly HashSet<string> Lines = new(); // every line its notes have had here
        public readonly HashSet<string> Added = new(); // see NoteText.Join
        public string? Settled;                        // what was last put in the file to settle a difference

        // Tasks of a computer without Google, while this one has it: not shown here, but kept in the file.
        public List<DailyGoal> Elsewhere = new();
    }

    // `past`: a day before the one on screen. `had` is every task there has been on this computer: one that's gone was
    // taken off here. `arrived` gets the ones that weren't here yet. Changed: the day here is different now. Save: the
    // file is missing something from here.
    public static (bool Changed, bool Save) Fold(DailyPlan here, DailyPlan there, Known known, bool google, bool past, ISet<string> had, List<DailyGoal> arrived)
    {
        var (before, other) = (Print(here, google), Print(there, google));
        if (before == other)
        {
            here.Edits = Edits.Join(here.Edits, there.Edits);
            return (false, false);
        }

        var compared = there.Edits == null ? Edits.Copy.Both : Edits.Compare(here.Edits, there.Edits);
        if (there.Edits == null)
        {
            // Saved by a version that doesn't count changes, so its copy may be old: what has never been here is added, and
            // nothing that's here is changed or taken out.
            if (NoteText.FromOldVersion(here.Notes, there.Notes, known.Lines, known.Added, ref known.FromOld) is { } notes) here.Notes = notes;
            if (!past) AddFromOldVersion(here, there, known, google, had); // until 1.53 every day before had copies of its own
        }
        else
        {
            switch (compared)
            {
                case Edits.Copy.Older:
                    return (false, true);
                case Edits.Copy.Newer:
                    TakeAll(here, there, known, google, past, had, arrived);
                    break;
                case Edits.Copy.Both:
                    Combine(here, there, known, google, past, had, arrived);
                    break;
                case Edits.Copy.Same:
                    Settle(here, there, before, other, known, google, past, had, arrived);
                    break;
            }
            here.Edits = Edits.Join(here.Edits, there.Edits);
            known.Start = Copy(here);
        }
        here.CarryOverHandled |= there.CarryOverHandled;
        here.Planned |= there.Planned;
        if (string.IsNullOrWhiteSpace(here.Notes)) here.Notes = null;
        var after = Print(here, google);
        var save = after != other && compared switch
        {
            Edits.Copy.Newer => false,                   // it knows everything from here: what's kept anyway is only for this computer
            Edits.Copy.Same => known.Settled != after,   // once, or two computers would go on correcting each other
            _ => true
        };
        if (save && compared == Edits.Copy.Same) known.Settled = after;
        return (after != before, save);
    }

    private static void TakeAll(DailyPlan here, DailyPlan there, Known known, bool google, bool past, ISet<string> had, List<DailyGoal> arrived)
    {
        here.Notes = there.Notes;
        if (google)
        {
            TakeMarks(here, there, known, (_, _) => true, past, had, arrived);
            return;
        }
        here.Extra = there.Extra;
        foreach (var task in there.Goals)
        {
            if (Find(here.Goals, task) is not { } mine) arrived.Add(task);
            else if (mine.Done && !task.Done && task.TaskId != null) Tick(task, mine); // ticked here; it's on Google's list too, but only the other computer can tell Google
        }
        here.Goals = there.Goals.ToList();
    }

    private static void AddFromOldVersion(DailyPlan here, DailyPlan there, Known known, bool google, ISet<string> had)
    {
        foreach (var task in there.Goals.Where(g => Find(here.Goals, g) == null && !Keys(g).Any(had.Contains)).ToList())
        {
            if (google && task.TaskId != null) continue; // Google brings it
            if (google) known.Elsewhere.Add(task);
            here.Goals.Add(task);
        }
    }

    // Changed in both places since they were last the same.
    private static void Combine(DailyPlan here, DailyPlan there, Known known, bool google, bool past, ISet<string> had, List<DailyGoal> arrived)
    {
        var start = known.Start;
        var shared = Edits.Knows(there.Edits, start.Edits); // the other copy was made from `start` as well

        if (shared && NoteText.Same(here.Notes, start.Notes)) here.Notes = there.Notes;
        else if (!NoteText.Same(there.Notes, start.Notes)) here.Notes = NoteText.Join(here.Notes, there.Notes, known.Lines, known.Added);

        // What was left alone here is as it is there. What neither can be sure of is what it's set to, wherever that is.
        bool Theirs(DailyGoal mine, Func<DailyGoal, object?> of) =>
            (shared ? Find(start.Goals, mine) : null) is { } was ? Equals(of(mine), of(was)) : of(mine) is null or false or (null, null);

        if (google)
        {
            TakeMarks(here, there, known, Theirs, past, had, arrived);
            return;
        }
        foreach (var task in there.Goals)
        {
            if (Find(here.Goals, task) is not { } mine)
            {
                if (Keys(task).Any(had.Contains)) continue;
                here.Goals.Add(task);
                arrived.Add(task);
                continue;
            }
            if (Theirs(mine, g => g.Done)) Tick(mine, task);
            if (Theirs(mine, g => g.Starred)) mine.Starred = task.Starred;
            if (Theirs(mine, g => (g.Due, g.DueTime))) (mine.Due, mine.DueTime) = (task.Due, task.DueTime);
            if (Theirs(mine, g => (g.MyDay, g.NotMyDay))) (mine.MyDay, mine.NotMyDay) = (task.MyDay, task.NotMyDay);
            if (Theirs(mine, g => (g.ProjectId, g.ProjectName))) (mine.ProjectId, mine.ProjectName, mine.Group) = (task.ProjectId, task.ProjectName, task.Group);
            if (shared && Find(start.Goals, mine)?.Text == mine.Text) mine.Text = task.Text;
            mine.TaskId ??= task.TaskId;
            mine.ListId ??= task.ListId;
        }
        if (shared)
            here.Goals.RemoveAll(g => Find(there.Goals, g) == null && Find(start.Goals, g) is { } was && Print(was, false) == Print(g, false)); // taken off there
    }

    private static void TakeMarks(DailyPlan here, DailyPlan there, Known known, Func<DailyGoal, Func<DailyGoal, object?>, bool> theirs, bool past, ISet<string> had,
        List<DailyGoal> arrived)
    {
        foreach (var task in there.Goals.Where(g => g.TaskId != null))
        {
            if (Find(here.Goals, task) is { } mine)
            {
                if (theirs(mine, g => (g.MyDay, g.NotMyDay))) (mine.MyDay, mine.NotMyDay) = (task.MyDay, task.NotMyDay);
                if (theirs(mine, g => g.DueTime)) mine.DueTime = task.DueTime;
            }
            else if (!past && !task.Done && !Keys(task).Any(had.Contains))
            {
                here.Goals.Add(task); // just added there; Google brings the rest of it
                arrived.Add(task);
            }
        }
        here.Goals.RemoveAll(known.Elsewhere.Contains);
        known.Elsewhere = there.Goals.Where(g => g.TaskId == null && Find(here.Goals, g) == null).ToList();
        here.Goals.AddRange(known.Elsewhere);
    }

    // Two computers put the same changes together at the same moment, and it came out a little different. Both take the
    // same one, so they don't go on correcting each other; no line of either is left out.
    private static void Settle(DailyPlan here, DailyPlan there, string mine, string theirs, Known known, bool google, bool past, ISet<string> had, List<DailyGoal> arrived)
    {
        var (a, b) = (here.Notes, there.Notes);
        var takeTheirs = string.CompareOrdinal(theirs, mine) > 0;
        if (takeTheirs) TakeAll(here, there, known, google, past, had, arrived);
        var (kept, other) = takeTheirs ? (b, a) : (a, b);
        here.Notes = NoteText.Join(kept, other, new HashSet<string>(), new HashSet<string>());
    }

    private static void Tick(DailyGoal task, DailyGoal like)
    {
        task.CompletedAt = like.CompletedAt; // first, or ticking it stamps the time now
        task.Done = like.Done;
    }

    public static DailyGoal? Find(IEnumerable<DailyGoal> tasks, DailyGoal task) =>
        tasks.FirstOrDefault(g => g.Id == task.Id || (g.TaskId != null && g.TaskId == task.TaskId));

    public static IEnumerable<string> Keys(DailyGoal task) => new[] { task.Id, task.TaskId, task.CarriedFromId }.OfType<string>();

    public static DailyPlan Copy(DailyPlan day) => new()
    {
        Date = day.Date, Notes = day.Notes, CarryOverHandled = day.CarryOverHandled, Planned = day.Planned, Extra = day.Extra,
        Edits = day.Edits == null ? null : new Dictionary<string, int>(day.Edits), Goals = day.Goals.Select(g => g.Copy()).ToList()
    };

    // Everything about a day that counts as a change to it, as one text to compare.
    public static string Print(DailyPlan day, bool google)
    {
        var print = new StringBuilder(string.Join('\n', NoteText.Lines(day.Notes))).Append('\u001E').Append(day.CarryOverHandled).Append(day.Planned ? "planned" : "");
        foreach (var task in day.Goals.Select(g => Print(g, google)).OfType<string>().Order(StringComparer.Ordinal)) print.Append('\u001E').Append(task);
        return print.ToString();
    }

    private static string? Print(DailyGoal g, bool google)
    {
        if (google && g.TaskId != null)
            return g.MyDay == null && g.NotMyDay == null && g.DueTime == null ? null : string.Join('\u001F', g.TaskId, g.MyDay, g.NotMyDay, g.DueTime);
        return string.Join('\u001F', g.StableKey, g.Text, g.Done, g.TaskId == null ? g.CompletedAt?.ToUniversalTime().Ticks : null, g.Starred,
            g.Due, g.DueTime, g.MyDay, g.NotMyDay, g.ProjectId, g.ProjectName, g.Group, g.ListId, g.TaskId == null ? g.CarriedFromId : null);
    }
}
