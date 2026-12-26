using BijouHub.Models;
using BijouHub.Services;

// Planning the day: reading what's typed, what's suggested, and when it all goes.
static class Morning
{
    public static void Run(Action<bool, string> check)
    {
        void Check(bool ok, string what) => check(ok, "the day: " + what);
        var day = new DateTime(2026, 12, 25); // a Friday
        var nine = day.AddHours(9);
        static string When(DayInput.Item i) => i.Start is { } s ? $"{i.Text} {s:H:mm}-{(i.End!.Value.Date > s.Date ? "24:00" : i.End.Value.ToString("H:mm"))}" : i.Text;
        void Reads(string text, string expected, DateTime? now = null)
        {
            var got = string.Join(" | ", DayInput.Read(text, now ?? nine).Select(When));
            Check(got == expected, $"“{text}” is {expected}{(got == expected ? "" : $" (got {got})")}");
        }

        Reads("class 2-4pm", "Class 14:00-16:00");
        Reads("Class 2-4", "Class 14:00-16:00");
        Reads("class 2pm-4pm, gym at 6, call mom", "Class 14:00-16:00 | Gym 18:00-19:00 | Call mom");
        Reads("lecture 11-1pm", "Lecture 11:00-13:00");
        Reads("lecture 11am to 1", "Lecture 11:00-13:00");
        Reads("work 9 to 5", "Work 9:00-17:00", day.AddHours(8));
        Reads("dentist 10:30", "Dentist 10:30-11:30");
        Reads("dentist at 10:30 for 30 min", "Dentist 10:30-11:00");
        Reads("gym 6pm 1h 30m", "Gym 18:00-19:30");
        Reads("lunch at noon", "Lunch 12:00-13:00");
        Reads("6pm dinner with Sam", "Dinner with Sam 18:00-19:00");
        Reads("call at 8", "Call 20:00-21:00", day.AddHours(15));
        Reads("call at 8", "Call 8:00-9:00", day.AddHours(7));
        Reads("shift 8-10", "Shift 20:00-22:00", day.AddHours(15));
        Reads("party 10pm-2am", "Party 22:00-24:00");
        Reads("film 15:30-17:00", "Film 15:30-17:00");
        Reads("12-1 lunch", "Lunch 12:00-13:00");
        Reads("2-4", "Busy 14:00-16:00");
        // numbers that aren't times
        Reads("Problem set 9", "Problem set 9");
        Reads("read chapter 3-4", "Read chapter 3-4");
        Reads("read 10-20 pages", "Read 10-20 pages");
        Reads("Export shorts 1 to 4", "Export shorts 1 to 4");
        Reads("buy 2 apples", "Buy 2 apples");
        Reads("render the 4k version", "Render the 4k version");
        Reads("24/7 stream idea", "24/7 stream idea");
        Reads("watch S2E4", "Watch S2E4");
        Reads(" ; , \n", "");
        Reads("", "");

        // ---- steps as tasks
        Goal Step(string name, bool done = false, params Goal[] inside) => new() { Name = name, IsComplete = done, SubGoals = new(inside) };
        var raft = new Project { Name = "Raft", IsMain = true };
        foreach (var top in new[] { Step("Editing", false, Step("Rough cut", true), Step("Sound"), Step("Captions"), Step(" ")), Step("Animation", false, Step("Boat"), Step("Sound")), Step("Upload") }) raft.Goals.Add(top);
        Check(string.Join(",", Steps.Open(raft).Select(s => Steps.Text(raft, s.Step))) == "Editing: Sound,Boat,Upload,Captions,Animation: Sound", "the next step of each part comes first, and ones with the same name say which part");
        Check(Steps.Progress(raft) == (1, 7), "progress counts the steps inside the parts");
        Check(Steps.For(new DailyGoal { Text = "animation: sound " }, raft) == raft.Goals[1].SubGoals[1], "a task finds its step by its words");
        Check(Steps.For(new DailyGoal { Text = "Sound" }, raft) == null, "but not when two steps could be meant");
        Check(Steps.For(new DailyGoal { Text = "" }, raft) == null, "and an empty one stands for nothing");

        // ---- what's suggested
        var city = new Project { Name = "City" };
        city.Goals.Add(Step("Script")); city.Goals.Add(Step("Record"));
        var empty = new Project { Name = "Empty", IsMain = true };
        var videos = new List<Project> { empty, city, raft };
        var tasks = new List<DailyGoal>
        {
            new() { Id = "socks", Text = "Organize socks" }, new() { Id = "closet", Text = "Clean the closet" },
            new() { Id = "boat", Text = "boat", ProjectId = raft.Id }, new() { Id = "sponsor", Text = "Reply to the sponsor", Due = "2026-12-24" },
            new() { Id = "later", Text = "Next week", Due = "2026-12-30" }, new() { Id = "done", Text = "Done", Done = true }
        };
        var none = new List<CalendarEvent>();
        List<Pick> Offer(Energy energy = Energy.Normal, List<CalendarEvent>? events = null, DateTime? now = null) =>
            MorningPlan.Candidates(tasks, videos, new[] { empty, raft }, events ?? none, _ => null, now ?? nine, energy);
        var offer = Offer();
        Check(offer[0].Key == "sponsor" && offer[0].Late && offer[0].Why == "Was due yesterday", $"what's late comes first ({offer[0].Text}, {offer[0].Why})");
        tasks[0].Due = "2026-12-25"; tasks[0].DueTime = "08:00";
        Check(Offer().First(p => p.Key == "socks") is { Late: true, Why: "Was due at 8:00 AM" }, "due earlier today is late too");
        (tasks[0].Due, tasks[0].DueTime) = (null, null);
        Check(offer[1].Text == "Editing: Sound" && offer[1].Project == raft && offer[1].Minutes == 60, "then the next step of the video being worked on, not one with nothing to do");
        Check(offer.Count(p => Steps.Same(p.Text, "Boat")) == 1, "a step that's a task already isn't offered twice");
        Check(offer.All(p => p.Key is not ("later" or "done")), "nor what's for later, or done");

        var plan = MorningPlan.Choose(offer, 180, Energy.Normal);
        var text = string.Join(", ", plan.Select(p => $"{p.Text} {p.Minutes}"));
        Check(text == "Reply to the sponsor 30, Editing: Sound 60, boat 60, Upload 30", $"three hours: {text}");
        text = string.Join(", ", MorningPlan.Choose(offer.Where(p => p.Key != "sponsor").ToList(), 180, Energy.Normal).Select(p => p.Text));
        Check(text == "Editing: Sound, Organize socks, boat, Upload", $"with only videos in it, one small thing gets in too: {text}");
        text = string.Join(", ", MorningPlan.Choose(Offer(Energy.Low), 60, Energy.Low).Select(p => $"{p.Text} {p.Minutes}"));
        Check(text == "Reply to the sponsor 15, Organize socks 15, Editing: Sound 30", $"an hour on a slow day: {text}");
        var most = MorningPlan.Choose(Offer(Energy.Low), 480, Energy.Low);
        Check(most.Count == 3, "a slow day never gets more than three");
        Check(MorningPlan.Choose(Offer(Energy.High), 30, Energy.High).Single() is { Text: "Reply to the sponsor", Minutes: 30 }, "half an hour gets one thing");
        var ticked = Offer(Energy.Low);
        ticked.Last(p => p.Text != "Organize socks").Picked = true;
        var with = MorningPlan.Choose(ticked, 30, Energy.Low);
        Check(with.Any(p => p.Picked), "what was ticked by hand is in, however little time there is");
        tasks[3].Due = null;
        Check(MorningPlan.Choose(Offer(Energy.High), 45, Energy.High)[0] is { Text: "Editing: Sound", Minutes: 45 }, "a long sitting is cut to the time there is");
        MyDay.Add(tasks[1], "2026-12-25");
        Check(MorningPlan.Choose(Offer(), 60, Energy.Normal)[0].Key == "closet", "what's on My Day already is in it");
        var tight = new List<Pick> { new() { Key = "a", Text = "a", Mine = true, Minutes = 60 }, new() { Key = "b", Text = "b", Typed = true, Minutes = 15 }, new() { Key = "c", Text = "c", Mine = true, Minutes = 60 } };
        Check(string.Join(",", MorningPlan.Choose(tight, 90, Energy.Normal).Select(p => p.Minutes)) == "45,15,30", "with too little time for all of it, the long ones get shorter");
        Check(MorningPlan.Choose(new List<Pick>(), 120, Energy.Normal).Count == 0, "with nothing to do there's nothing in it");

        // what was noted down last time goes before the next step
        raft.Notes.Add(new ProjectNote { Timestamp = day.AddDays(-1), Text = "Did: sound  |  Next: fix the ending" });
        Check(Offer().First(p => p.Project == raft) is { Text: "fix the ending", Why: "Your note from yesterday" }, "the last note's Next comes before the next step");
        raft.Notes.Add(new ProjectNote { Timestamp = day.AddHours(-1), Text = "Did: more  |  Next: captions" });
        Check(Offer().Where(p => p.Project == raft).All(p => !p.Key.StartsWith("note:")), "unless it's one of the steps");

        // ---- when it all goes
        var lecture = new CalendarEvent { Title = "Lecture", Start = day.AddHours(10), End = day.AddHours(12) };
        Pick Do(string name, int minutes) => new() { Key = name, Text = name, Minutes = minutes };
        string Lay(DateTime from, List<Pick> left, params Pick[] picks) =>
            string.Join(", ", MorningPlan.LayOut(picks, new[] { lecture }, from, left).Select(s => $"{s.Pick?.Text ?? s.Event!.Title} {s.Start:H:mm}-{s.End:H:mm}"));
        var over = new List<Pick>();
        text = Lay(day.AddHours(9).AddMinutes(3), over, Do("Cut", 60), Do("Mail", 30), Do("Sound", 60));
        Check(text == "Mail 9:15-9:45, Lecture 10:00-12:00, Cut 12:00-13:00, Sound 13:15-14:15" && over.Count == 0, $"a short thing goes in the gap before class ({text})");
        text = Lay(day.AddHours(22).AddMinutes(30), over, Do("Cut", 60), Do("Sound", 60));
        Check(text == "Lecture 10:00-12:00, Cut 22:30-23:30" && over.Single().Text == "Sound", $"late at night, what no longer fits is said ({text})");
        over.Clear();
        Check(Lay(day.AddHours(23).AddMinutes(50), over, Do("Cut", 30)) == "Lecture 10:00-12:00" && over.Count == 1, "and nothing runs past midnight");

        // a task that has its time already isn't offered; one whose time went by undone is
        var set = new List<CalendarEvent> { new() { Start = day.AddHours(15), End = day.AddHours(16), TaskKey = "socks" }, new() { Start = day.AddHours(7), End = day.AddHours(8), TaskKey = "closet" } };
        Check(Offer(events: set) is var o && o.All(p => p.Key != "socks") && o.Any(p => p.Key == "closet"), "what has its time later isn't offered, what's gone by undone is");

        // ---- Home follows the plan
        DailyGoal Mine(string id, string? due = null) { var g = new DailyGoal { Id = id, Text = id, Due = due == null ? null : "2026-12-25", DueTime = due }; MyDay.Add(g, "2026-12-25"); return g; }
        var dueLater = Mine("call", "16:00"); var cut = Mine("cut"); var cutBlock = DayPlanner.Block(cut, day.AddHours(9.5), day.AddHours(10.5), "#123456");
        var up = NextUp.Pick(new List<DailyGoal> { dueLater, cut }, new List<CalendarEvent> { cutBlock }, new List<Project>(), nine);
        Check(up.Task == cut && up.Detail == "Planned for 9:30 AM", "with everything at a time, Home points at the first, not at what's due in the afternoon");
        up = NextUp.Pick(new List<DailyGoal> { dueLater }, none, new List<Project>(), nine);
        Check(up.Task == dueLater && up.Detail == "4:00 PM", "what's due later is still there when it's the only thing");

        // ---- how long a day usually is
        SessionRecord Worked(int daysAgo, int minutes) => new() { StartTime = nine.AddDays(-daysAgo), EndTime = nine.AddDays(-daysAgo).AddMinutes(minutes), ActiveSeconds = minutes * 60 };
        Check(MorningPlan.Usual(new[] { Worked(7, 100), Worked(14, 122), Worked(21, 300), Worked(1, 20), Worked(2, 20), Worked(0, 999) }, day) == (120, true), "a usual Friday is the middle one of the Fridays");
        Check(MorningPlan.Usual(new[] { Worked(7, 100), Worked(1, 60), Worked(2, 45) }, day) == (60, false), "with too few Fridays it's any day");
        Check(MorningPlan.Usual(new[] { Worked(7, 100), Worked(90, 60), Worked(200, 45) }, day) == null, "and with nothing lately, nothing is said");
        Check(MorningPlan.Nearest(130, MorningPlan.Lengths) == 120 && MorningPlan.Nearest(1000, MorningPlan.Lengths) == 480, "the nearest length on offer");
    }
}
