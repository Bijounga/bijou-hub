using System.Collections.ObjectModel;
using BijouHub.Models;
using BijouHub.Services;

// Adding, removing and moving a video's steps, and how much each one counts.
static class StepEditing
{
    public static void Run(Action<bool, string> check)
    {
        void Check(bool ok, string what) => check(ok, "steps: " + what);
        static ObservableCollection<Goal> List(params (string Name, double Share)[] steps) => new(steps.Select(s => new Goal { Name = s.Name, Weight = s.Share }));
        static string Show(IEnumerable<Goal> steps) => string.Join(" ", steps.Select(s => $"{s.Name}{s.Weight:0.##}"));

        var list = List(("a", 50), ("b", 30), ("c", 20));
        var d = StepEdits.Add(list, "d");
        Check(list.Sum(g => g.Weight) == 100 && d.Weight == 25, $"a new one gets an even share, the rest keep their proportions ({Show(list)})");
        StepEdits.Remove(list, d);
        Check(list.Sum(g => g.Weight) == 100 && Math.Abs(list[0].Weight - 50) <= 1 && Math.Abs(list[1].Weight - 30) <= 1, $"taking it out gives it back ({Show(list)})");
        for (var i = 0; i < 13; i++) StepEdits.Add(list, "x", 1);
        Check(list.Sum(g => g.Weight) == 100 && list.All(g => g.Weight >= 0 && g.Weight == Math.Floor(g.Weight)), $"sixteen add up to 100 in whole numbers ({Show(list)})");
        var even = List(); for (var i = 0; i < 15; i++) StepEdits.Add(even, "x");
        Check(even.Sum(g => g.Weight) == 100 && even.Max(g => g.Weight) - even.Min(g => g.Weight) <= 2, $"added one by one they stay about even ({Show(even)})");

        list = List(("a", 60), ("b", 30), ("c", 10));
        StepEdits.Move(list, list, list[2], before: list[0]);
        Check(Show(list) == "c10 a60 b30", "moving within a part changes no share");
        StepEdits.Move(list, list, list[0], after: list[1]); Check(Show(list) == "a60 c10 b30", "to after another");
        StepEdits.Move(list, list, list[0]); Check(Show(list) == "c10 b30 a60", "to the end");
        StepEdits.Move(list, list, list[1], before: list[1]); Check(Show(list) == "c10 b30 a60", "onto itself does nothing");
        var other = List(("x", 100));
        var b = list[1]; StepEdits.Move(list, other, b, before: other[0]);
        Check(other[0] == b && Show(other) == "b50 x50" && list.Sum(g => g.Weight) == 100 && !list.Contains(b), $"to another part, both still add up ({Show(list)} | {Show(other)})");
        StepEdits.Move(list, other, b); Check(other.Count == 2, "one that isn't there isn't moved twice");

        list = List(("a", 50), ("b", 30), ("c", 20));
        StepEdits.SetShare(list, list[0], 80); Check(Show(list) == "a80 b12 c8", "setting a share, the others follow");
        StepEdits.SetShare(list, list[0], 400); Check(Show(list) == "a100 b0 c0", "never over 100");
        StepEdits.SetShare(list, list[0], 0); Check(Show(list) == "a0 b50 c50", "from nothing, an even split");
        StepEdits.SetShare(list, list[0], double.NaN); Check(list.Sum(g => g.Weight) == 100, "no number is no change");
        var one = List(("only", 100)); StepEdits.SetShare(one, one[0], 5); Check(one[0].Weight == 100, "the only one is all of it");

        Check(string.Join("|", StepEdits.Lines("- Script\r\n* Record\n1. Rough cut\n[ ] Sound\n- [x] Captions\n\n  2) Upload  \n3D model")) == "Script|Record|Rough cut|Sound|Captions|Upload|3D model", "a pasted list loses its bullets, not its words");
        Check(StepEdits.Lines("just one").Single() == "just one" && StepEdits.Lines(null).Count == 0, "one line, or none");

        var part = new Goal { Name = " First ", Weight = 50, SubGoals = List(("s1", 50), (" ", 50)) }; var nameless = new Goal { Name = "", Weight = 25, SubGoals = List(("s2", 100)) };
        var all = new ObservableCollection<Goal> { part, nameless, new() { Name = "  ", Weight = 25 } };
        StepEdits.Tidy(all);
        Check(all.Count == 2 && part.Name == "First" && Show(part.SubGoals) == "s1100" && nameless.Name == "Untitled part" && all.Sum(g => g.Weight) == 100, "what has no name goes, unless there are steps in it");
    }
}
