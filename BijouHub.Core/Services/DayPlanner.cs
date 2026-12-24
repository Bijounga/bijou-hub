using BijouHub.Models;

namespace BijouHub.Services;

// Blocking out a day: where the next free stretch is, what's on right now, and what's next.
public static class DayPlanner
{
    public const int DefaultMinutes = 60;
    private const int Snap = 15;

    // The first free stretch of `minutes` on the day of `from`, at or after it, on a quarter hour and
    // clear of everything already there. A day too full for that offers a shorter gap (down to half an
    // hour), then nothing.
    public static (DateTime Start, DateTime End)? NextFree(IEnumerable<CalendarEvent> events, DateTime from, int minutes = DefaultMinutes)
    {
        var midnight = from.Date.AddDays(1);
        var taken = events.Where(e => e.End > from && e.Start < midnight).OrderBy(e => e.Start).ToList();
        (DateTime Start, DateTime End)? shorter = null;

        var start = RoundUp(from);
        foreach (var busy in taken.Append(null))
        {
            var end = busy?.Start ?? midnight;
            var room = (end - start).TotalMinutes;
            if (room >= minutes) return (start, start.AddMinutes(minutes));
            if (shorter == null && room >= 30) shorter = (start, start.AddMinutes(Math.Floor(room / Snap) * Snap));
            if (busy != null && busy.End > start) start = RoundUp(busy.End);
            if (start >= midnight) break;
        }
        return shorter;
    }

    // A block for each task, one after another from `from` on, around what's already there and with a
    // quarter hour to breathe in between. A task that has its time already, or is due at a set one, is
    // left alone, and so is whatever no longer fits before midnight.
    public static List<CalendarEvent> FitIn(IEnumerable<DailyGoal> tasks, IEnumerable<CalendarEvent> events, DateTime from,
        Func<DailyGoal, string> color, Func<DailyGoal, int>? minutes = null)
    {
        var added = new List<CalendarEvent>();
        var taken = events.ToList();
        foreach (var task in tasks)
        {
            if (task.DueTime != null || taken.Any(e => e.TaskKey == task.StableKey && e.End > from && e.Start.Date == from.Date)) continue;
            if (NextFree(taken, from, minutes?.Invoke(task) ?? DefaultMinutes) is not { } slot) break;
            var block = Block(task, slot.Start, slot.End, color(task));
            added.Add(block);
            taken.Add(block);
            from = slot.End.AddMinutes(Snap);
            if (from.Date != slot.Start.Date) break;
        }
        return added;
    }

    // A calendar block for a task.
    public static CalendarEvent Block(DailyGoal goal, DateTime start, DateTime end, string color) => new()
    {
        Title = goal.Text, Start = start, End = end, Color = color, TaskKey = goal.StableKey, ProjectId = goal.ProjectId
    };

    // What's on now. With two at once, the one that started last (it's the more specific).
    public static CalendarEvent? Current(IEnumerable<CalendarEvent> events, DateTime now) =>
        events.Where(e => e.Start <= now && e.End > now).OrderByDescending(e => e.Start).FirstOrDefault();

    // What's next today.
    public static CalendarEvent? Next(IEnumerable<CalendarEvent> events, DateTime now) =>
        events.Where(e => e.Start > now && e.Start.Date == now.Date).OrderBy(e => e.Start).FirstOrDefault();

    // Blocks that began after `since`, up to now: the ones to announce.
    public static List<CalendarEvent> Starting(IEnumerable<CalendarEvent> events, DateTime since, DateTime now) =>
        events.Where(e => e.Start > since && e.Start <= now && e.End > now).OrderBy(e => e.Start).ToList();

    // Blocks follow a task whose key changed (it was just created on Google and got its id there).
    public static bool Rekey(IEnumerable<CalendarEvent> events, string oldKey, string newKey)
    {
        var changed = false;
        foreach (var e in events.Where(e => e.TaskKey == oldKey))
        {
            e.TaskKey = newKey;
            changed = true;
        }
        return changed;
    }

    private static DateTime RoundUp(DateTime time)
    {
        var minutes = (int)Math.Ceiling(time.TimeOfDay.TotalMinutes / Snap) * Snap;
        return time.Date.AddMinutes(minutes);
    }
}
