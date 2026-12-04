using System.IO;
using System.Text.Json;

namespace BijouHub.Services;

// The order the user dragged their tasks into, by DailyGoal.StableKey. It's one file in the sync
// folder, apart from the day's plan, so the order lasts past midnight and the phone can share it.
public static class TaskOrder
{
    public const string FileName = "task-order.json";
    private const int Keep = 1000;

    public static List<string> Parse(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? new List<string>() : JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }

    public static List<string> Load(string syncFolder)
    {
        try
        {
            var path = Path.Combine(syncFolder, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new List<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new List<string>();
        }
    }

    // `arranged` is the new sequence of some of the tasks (all of them, or one tab's). They swap
    // places among themselves; everything else stays where it was. Doing it twice changes nothing.
    public static List<string> Merge(IReadOnlyList<string> order, IReadOnlyList<string> arranged)
    {
        var wanted = arranged.Distinct().ToList();
        var all = order.Distinct().ToList();
        all.AddRange(wanted.Except(all).ToList());

        var moving = wanted.ToHashSet();
        var next = 0;
        for (var i = 0; i < all.Count; i++)
            if (moving.Contains(all[i])) all[i] = wanted[next++];

        return all.Count > Keep ? all.GetRange(all.Count - Keep, Keep) : all;
    }

    public static void Save(string syncFolder, IReadOnlyList<string> arranged) =>
        AtomicFile.WriteAllText(Path.Combine(syncFolder, FileName), JsonSerializer.Serialize(Merge(Load(syncFolder), arranged)));

    // In the saved order; tasks it doesn't know yet follow, as they were.
    public static List<T> Sort<T>(IEnumerable<T> tasks, Func<T, string> key, IReadOnlyList<string> order)
    {
        var place = new Dictionary<string, int>();
        for (var i = 0; i < order.Count; i++) place[order[i]] = i;
        return tasks.OrderBy(t => place.TryGetValue(key(t), out var at) ? at : int.MaxValue).ToList();
    }
}
