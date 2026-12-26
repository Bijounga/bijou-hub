using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using BijouHub.Models;

namespace BijouHub.Services;

// Changing a video's steps: adding, removing, moving them between its parts, and how much each counts. The
// shares of steps side by side add up to 100, in whole numbers, and keep their proportions when one comes or goes.
public static partial class StepEdits
{
    public static Goal Add(ObservableCollection<Goal> into, string name, int? at = null)
    {
        var step = new Goal { Name = name, Weight = 0 };
        Insert(into, step, at ?? into.Count);
        return step;
    }

    // `step` gets an even share; the others make room for it.
    public static void Insert(ObservableCollection<Goal> into, Goal step, int at)
    {
        into.Insert(Math.Clamp(at, 0, into.Count), step);
        step.Weight = Math.Round(100.0 / into.Count);
        Fit(into.Where(g => g != step).ToList(), 100 - step.Weight);
    }

    public static void Remove(ObservableCollection<Goal> from, Goal step)
    {
        if (from.Remove(step)) Fit(from, 100);
    }

    // To just before or just after another step, or to the end. Its share only changes when it goes to another list.
    public static void Move(ObservableCollection<Goal> from, ObservableCollection<Goal> to, Goal step, Goal? before = null, Goal? after = null)
    {
        if (step == before || step == after) return;
        int At() => before != null && to.IndexOf(before) is >= 0 and var b ? b : after != null && to.IndexOf(after) is >= 0 and var a ? a + 1 : to.Count;
        if (from == to)
        {
            var share = step.Weight;
            if (!from.Remove(step)) return;
            to.Insert(At(), step);
            step.Weight = share;
            return;
        }
        if (!from.Contains(step)) return;
        Remove(from, step);
        Insert(to, step, At());
    }

    public static void SetShare(ObservableCollection<Goal> all, Goal step, double share)
    {
        if (!all.Contains(step)) return;
        step.Weight = all.Count == 1 ? 100 : Math.Round(Math.Clamp(double.IsFinite(share) ? share : step.Weight, 0, 100));
        if (all.Count > 1) Fit(all.Where(g => g != step).ToList(), 100 - step.Weight);
    }

    // Whole shares adding up to `total`, as close as they can be to the proportions they had.
    private static void Fit(IReadOnlyList<Goal> steps, double total)
    {
        if (steps.Count == 0) return;
        var had = steps.Select(s => double.IsFinite(s.Weight) ? Math.Max(0, s.Weight) : 0).ToList();
        var sum = had.Sum();
        var exact = had.Select(w => sum > 0 ? w / sum * total : total / steps.Count).ToList();
        var whole = exact.Select(Math.Floor).ToList();
        // What rounding down left over goes, one each, to those it took the most from.
        foreach (var i in Enumerable.Range(0, steps.Count).OrderByDescending(i => exact[i] - whole[i]).Take((int)Math.Round(total - whole.Sum()))) whole[i]++;
        for (var i = 0; i < steps.Count; i++) steps[i].Weight = whole[i];
    }

    // A pasted list, one step a line, without its bullets, numbers and tick boxes.
    public static List<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => Bullet().Replace(l.Trim(), "").Trim()).Where(l => l.Length > 0).ToList();

    [GeneratedRegex(@"^(?:(?:[-*•–—▪◦]|\d{1,3}[.)])\s+)?(?:\[[ xX✓]?\]\s*)?")]
    private static partial Regex Bullet();

    // What's left without a name when the editor closes goes; a part without one that has steps gets a plain one.
    public static void Tidy(ObservableCollection<Goal> steps)
    {
        foreach (var step in steps.ToList())
        {
            foreach (var inside in step.SubGoals.Where(s => string.IsNullOrWhiteSpace(s.Name) && s.SubGoals.Count == 0).ToList()) Remove(step.SubGoals, inside);
            step.Name = step.Name.Trim();
            foreach (var inside in step.SubGoals) inside.Name = inside.Name.Trim();
            if (step.Name.Length > 0) continue;
            if (step.SubGoals.Count == 0) Remove(steps, step);
            else step.Name = "Untitled part";
        }
    }
}
