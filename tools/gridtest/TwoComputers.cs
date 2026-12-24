using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BijouHub.Models;
using BijouHub.Services;

// BijouHub open on two computers that share a folder, which can bring a file late or bring back an old one.
static class TwoComputers
{
    static string _folder = "";
    static Action<bool, string> _check = null!;
    static string At(string file) => Path.Combine(_folder, file);
    static readonly string Today = DailyPlanStore.Key(DateTime.Today), Yesterday = DailyPlanStore.Key(DateTime.Today.AddDays(-1));

    // One computer's copy of the videos, as the app keeps them.
    sealed class Pc
    {
        public readonly ProjectStore Store;
        public readonly ObservableCollection<Project> Projects;
        public readonly List<string> Shown = new(); // what the screen was told about
        public string? Typing; // still only on screen, for the first video

        public Pc(string name)
        {
            Store = new ProjectStore(name);
            Projects = new ObservableCollection<Project>(Store.Load());
            Store.NewsFound = Look;
            Store.Taken = changed => Shown.AddRange(changed.Select(p => p.Name));
            Store.BeforeTaking = () => { if (Typing != null) Projects[0].NotesPlainText = Typing; };
        }

        public Project this[string name] => Projects.First(p => p.Name == name);
        public string Notes => (Projects[0].NotesPlainText ?? "").Replace("\r\n", "\n").Replace("\n", "|");
        public void Save() => Store.Save(Projects);
        public void Look() => Store.TakeNews(Projects);
        public void Write(string notes) { Projects[0].NotesPlainText = notes.Replace("|", "\n"); Save(); }
    }

    // One computer's day, as the app keeps it: the tasks on screen are its own copies.
    sealed class Desk
    {
        public readonly DailyPlanStore Store;
        public DailyPlan Day;
        public int Told;

        public Desk(string name, bool google = false, string? day = null)
        {
            Store = new DailyPlanStore(name) { OnGoogle = () => google };
            Day = Store.LoadDay(DateTime.Parse(day ?? Today));
            var unfinished = Store.TakeUnfinished(Day);
            Day.Goals.AddRange(unfinished);
            Store.Shown = () => Day;
            Store.NewsFound = () => Store.TakeNews();
            Store.Taken = plan => { Told++; if (plan.Date == Day.Date) Day = plan; };
            Save();
        }

        public void Save() { Store.SaveDay(Day); Store.Flush(); }
        public void Look() { Store.TakeNews(); Store.Flush(); }
        public DailyGoal? Task(string text) => Day.Goals.FirstOrDefault(g => g.Text == text);
        public DailyGoal Add(string text, string? taskId = null) { var g = new DailyGoal { Text = text, TaskId = taskId }; Day.Goals.Add(g); Save(); return g; }
        public string Tasks => string.Join(",", Day.Goals.Select(g => g.Text + (g.Done ? "+" : "")).Order());
        public string Notes => (Day.Notes ?? "").Replace("\r\n", "\n").Replace("\n", "|");
    }

    static void Fresh(string file, object content)
    {
        foreach (var old in Directory.GetFiles(_folder, "projects*.json").Concat(Directory.GetFiles(_folder, "daily.json"))) File.Delete(old);
        File.WriteAllText(At(file), JsonSerializer.Serialize(content));
    }

    static void Check(bool ok, string what) => _check(ok, "two computers: " + what);
    static void Same(string got, string wanted, string what) => Check(got == wanted, what + (got == wanted ? "" : $"\n          got    {got}\n          wanted {wanted}"));

    // As a version from before the counts saves them: from its own memory, without what it doesn't know.
    static void OldVersionSaves(string file, object content)
    {
        var json = JsonSerializer.SerializeToNode(content)!.AsArray();
        foreach (var item in json) item!.AsObject().Remove("Edits");
        File.WriteAllText(At(file), json.ToJsonString());
    }

    static List<Project> OldVersion(string file = "projects.json") => JsonSerializer.Deserialize<List<Project>>(File.ReadAllText(At(file)))!;

    // Neither has anything new to say to the other: they don't go on writing.
    static bool Settles(params Action[] looks)
    {
        for (var round = 0; round < 6; round++) foreach (var look in looks) look();
        var before = Directory.GetFiles(_folder, "*.json").Select(SyncedFile.MarkOf).ToList();
        for (var round = 0; round < 3; round++) foreach (var look in looks) look();
        return before.SequenceEqual(Directory.GetFiles(_folder, "*.json").Select(SyncedFile.MarkOf));
    }

    static Project Video(string name, string? notes = null, params string[] steps)
    {
        var video = new Project { Name = name, NotesPlainText = notes };
        foreach (var step in steps) video.Goals.Add(new Goal { Name = step });
        return video;
    }

    public static void Run(string folder, Action<bool, string> check)
    {
        (_folder, _check) = (folder, check);
        Lines();
        Fields();
        Videos();
        LateFiles();
        OldVersions();
        Days();
        DaysWithGoogle();
        Pad();
        Leftovers();
        Random();
    }

    // ---------- Notes, line by line ----------

    static void Lines()
    {
        string Join(string here, string there, string had = "", string added = "") =>
            NoteText.Join(here.Replace("|", "\n"), there.Replace("|", "\n"), had.Split('|').ToHashSet(), added.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet()).Replace("\n", "|");

        Same(Join("a|b", "a|b|c"), "a|b|c", "a line added there comes in at the end");
        Same(Join("a|b|mine", "a|new|b"), "a|new|b|mine", "one added in the middle comes in where it was");
        Same(Join("a|mine", "a|theirs"), "a|theirs|mine", "both lines stay when each added one");
        Same(Join("a", "a|b", had: "b"), "a", "a line deleted here doesn't come back");
        Same(Join("", "x|y"), "x|y", "into empty notes");
        Same(Join("x|y", ""), "x|y", "and an empty copy takes nothing away");
        Same(Join("a|[x] film", "a|[ ] film|more"), "a|[x] film|more", "a ticked line is the same line");
        Same(Join("a|I am wri", "a|I am writing this", added: "I am wri"), "a|I am writing this", "a line still being typed there grows");

        // The cursor, shown as ^.
        string Caret(string before, string after)
        {
            var (at, to) = (before.IndexOf('^'), after.Replace("|", "\n"));
            return to.Insert(NoteText.Caret(before.Remove(at, 1).Replace("|", "\n"), at, to), "^").Replace("\n", "|");
        }
        Same(Caret("a|b^|c", "a|b|c|d"), "a|b^|c|d", "the cursor stays when a line comes in below it");
        Same(Caret("a|bo^ok|c", "new|a|book|c"), "new|a|bo^ok|c", "it goes down with its line when one comes in above");
        Same(Caret("a|book^", "new|a|book"), "new|a|book^", "at the end of a line too");
        Same(Caret("a|gone^", "a"), "a^", "and to the end when its line is gone");
        Same(Caret("^", "a|b"), "^a|b", "or stays in empty notes");
        Same(Join("a|to", "a|to|tomorrow", added: "to"), "a|to|tomorrow", "but not over a line that's still there");
        Same(Join("a|-|b", "a|-|b|-|c"), "a|-|b|-|c", "a line that comes back again and again");
        Same(Join("a|b", "a||b||c"), "a|b||c", "with the gap before it");
        Check(NoteText.Covers("a\nb\nc", "a\r\nc\r\n") && !NoteText.Covers("a\nc", "a\nb") && !NoteText.Covers("b\na", "a\nb") && NoteText.Covers("a", ""), "one text has everything of another, in order");
    }

    // Whatever gets added to a video or a day later has to count as a change, or it's never saved.
    static void Fields()
    {
        var skipped = new[] { "Id", "Edits", "Extra", "Date" };
        object? Other(Type type, object? now) =>
            type == typeof(string) ? now + "x" : type == typeof(bool) ? !(bool)now! : type == typeof(double) ? (double)now! + 1
            : type == typeof(int?) ? 7 : type == typeof(DateTime) || type == typeof(DateTime?) ? new DateTime(2020, 1, 1) : null;
        string Uncounted<T>(Func<T> make, Func<T, string> print, params string[] alsoSkipped) where T : class => string.Join(", ", typeof(T).GetProperties()
            .Where(p => p.SetMethod != null && p.GetCustomAttribute<JsonIgnoreAttribute>() is null or { Condition: not JsonIgnoreCondition.Always } && !skipped.Contains(p.Name) && !alsoSkipped.Contains(p.Name))
            .Where(p =>
            {
                var (a, b) = (make(), make());
                foreach (var (item, change) in new[] { (a, false), (b, true) })
                    if (change && Other(p.PropertyType, p.GetValue(item)) is { } value) p.SetValue(item, value);
                    else if (change) return false; // a list: checked by hand below
                return print(a) == print(b);
            }).Select(p => p.Name));

        Same(Uncounted(() => new Project { Id = "p" }, ProjectNews.Print), "", "every field of a video counts as a change");
        Same(Uncounted(() => new Goal { Id = "g" }, g => ProjectNews.Print(new Project { Id = "p", Goals = { g } })), "", "every field of a step");
        Same(Uncounted(() => new ProjectNote { Timestamp = new DateTime(2026, 1, 1) }, n => ProjectNews.Print(new Project { Id = "p", Notes = { n } })), "", "every field of a session note");
        Same(Uncounted(() => new DailyPlan { Date = Today }, d => PlanNews.Print(d, false)), "", "every field of a day");
        Same(Uncounted(() => new DailyGoal { Id = "t" }, t => PlanNews.Print(new DailyPlan { Goals = { t } }, false), "CreatedAt"), "", "every field of a task");
        var later = JsonSerializer.Deserialize<Project>("{\"Name\":\"v\",\"Later\":{\"a\":1},\"Completion\":0.5,\"Goals\":[{\"Name\":\"g\",\"Mood\":\"new\"}]}")!;
        var kept = JsonSerializer.Serialize(later.Clone());
        Check(kept.Contains("\"Later\":{\"a\":1}") && kept.Contains("\"Mood\":\"new\"") && kept.Split("\"Completion\"").Length == 3 && later.Extra!.Count == 1, "what a later version saves with a video isn't dropped");
        var day = JsonSerializer.Deserialize<DailyPlan>("{\"Date\":\"2026-01-01\",\"Later\":1,\"Goals\":[{\"Text\":\"t\",\"Mood\":2}]}")!;
        kept = JsonSerializer.Serialize(PlanNews.Copy(day));
        Check(kept.Contains("\"Later\":1") && kept.Contains("\"Mood\":2"), "or with a day");
    }

    // ---------- Videos ----------

    static void Videos()
    {
        Fresh("projects.json", new[] { Video("one", "intro\nplan", "write", "film"), Video("two") });
        var (pc, mac) = (new Pc("pc"), new Pc("mac"));

        // The one that went wrong: the PC had been open since the morning, and saved its old copy over what the Mac wrote.
        mac.Write("intro|plan|four hours of ideas");
        pc["two"].Goals.Add(new Goal { Name = "cut" });
        pc.Save();
        Same(pc.Notes, "intro|plan|four hours of ideas", "a save on the PC keeps what was written on the Mac");
        Same(string.Join(",", pc.Shown), "one", "and its screen shows it");
        mac.Look();
        Check(mac["two"].Goals.Count == 1 && mac.Notes.EndsWith("ideas"), "the Mac gets the PC's step, and keeps its notes");
        Check(Settles(pc.Look, mac.Look), "and then it's quiet");

        // Taking lines out counts too.
        mac.Write("intro|four hours of ideas");
        pc.Look();
        Same(pc.Notes, "intro|four hours of ideas", "a line deleted on the Mac is gone on the PC");

        // The same video changed on both before either saw the other's.
        var late = File.ReadAllText(At("projects.json"));
        pc.Write("intro|four hours of ideas|from the pc");
        File.WriteAllText(At("projects.json"), late); // the drive hasn't brought it yet
        File.SetLastWriteTimeUtc(At("projects.json"), DateTime.UtcNow.AddMinutes(-9));
        mac["one"].Goals[0].IsComplete = true;
        mac["one"].DueDate = "2027-01-05";
        mac.Write("intro|four hours of ideas|from the mac");
        pc.Look(); mac.Look();
        Check(pc.Notes == mac.Notes && pc.Notes.Contains("from the pc") && pc.Notes.Contains("from the mac") && pc.Notes.Contains("four hours"), $"written on both at once: both are there ({pc.Notes})");
        Check(pc["one"].Goals[0].IsComplete && pc["one"].DueDate == "2027-01-05", "with the step ticked and the date set on the Mac");
        Check(Settles(pc.Look, mac.Look), "and then it's quiet again");

        // What's on screen stays the same object: a running session holds on to its video and step.
        var (video, step) = (pc["one"], pc["one"].Goals[1]);
        mac["one"].Goals.Insert(0, new Goal { Name = "script" });
        mac["one"].Goals[2].Name = "film it";
        mac.Save(); pc.Look();
        Check(ReferenceEquals(video, pc["one"]) && ReferenceEquals(step, pc["one"].Goals[2]) && step.Name == "film it", "a video and its steps are updated in place");

        // Typing that isn't in the video yet when the news comes in.
        mac["one"].Goals[0].IsComplete = true; mac.Save();
        pc.Typing = pc["one"].NotesPlainText + "\nhalf a sen";
        pc.Look(); pc.Typing = null;
        Check(pc.Notes.EndsWith("half a sen") && pc["one"].Goals[0].IsComplete, "what's being typed goes in before the news does");
        mac.Look();
        Check(mac.Notes.EndsWith("half a sen"), "and is saved with it");

        // New and deleted videos.
        mac.Projects.Add(Video("three")); mac.Save();
        pc.Projects.Add(Video("four")); pc.Save(); mac.Look();
        Check(pc.Projects.Count == 4 && mac.Projects.Count == 4, "a video made on each is on both");
        pc.Projects.Remove(pc["two"]); pc.Save();
        mac.Look();
        Check(mac.Projects.All(p => p.Name != "two") && mac.Projects.Count == 3 && mac.Shown[^1] == "two", "one deleted on the PC is gone on the Mac");
        mac["three"].Name = "third"; mac.Save(); pc.Look();
        Check(pc.Projects.Count == 3 && pc["third"].Name == "third", "and doesn't come back from there");
        pc.Projects.Remove(pc["four"]); late = File.ReadAllText(At("projects.json")); pc.Save();
        File.WriteAllText(At("projects.json"), late); // not there yet when the Mac writes in it
        mac["four"].NotesPlainText = "still working on this"; mac.Save(); pc.Look(); mac.Look();
        Check(pc.Projects.Any(p => p.Name == "four") && mac["four"].NotesPlainText == "still working on this", "unless it was worked on meanwhile: then it stays");
        mac.Store.InUse = p => p.Name == "four";
        pc.Projects.Remove(pc["four"]); pc.Save(); mac.Look();
        Check(mac.Projects.Any(p => p.Name == "four"), "a video in a running session isn't taken away");
        mac.Store.InUse = null;
        Check(Settles(pc.Look, mac.Look), "quiet after deleting");

        // Nothing changed: nothing written.
        var mark = SyncedFile.MarkOf(At("projects.json"));
        Thread.Sleep(20); pc.Save(); pc.Save(); mac.Save();
        Check(mark == SyncedFile.MarkOf(At("projects.json")), "saving without a change doesn't write the file again");
        Check(new Pc("pc").Projects.Count == pc.Projects.Count && Directory.GetFiles(_folder, "*.tmp").Length == 0, "opened again, it's all there");

        // The formatted notes on Windows: kept when only the words around them changed.
        var formatted = new Project { Name = "rich", NotesPlainText = "a\nb", FreeformNotesXaml = "RICH(a b)" };
        Fresh("projects.json", new[] { formatted });
        (pc, mac) = (new Pc("pc"), new Pc("mac"));
        pc.Store.Format = (rich, was, text) => was == "a\nb" ? rich[..^1] + " + " + text.Split('\n')[^1] + ")" : null;
        mac["rich"].FreeformNotesXaml = null; mac.Write("a|b|c");
        pc.Look();
        Check(pc["rich"].FreeformNotesXaml == "RICH(a b + c)" && pc.Notes == "a|b|c", "notes edited on the Mac keep their formatting on the PC");
        mac.Look();
        Check(Settles(pc.Look, mac.Look) && mac["rich"].FreeformNotesXaml == "RICH(a b + c)", "and that settles too");
    }

    // ---------- The drive is behind ----------

    static void LateFiles()
    {
        // The Mac was offline: it goes on from this morning's file, and its own save lands on top of the PC's day.
        Fresh("projects.json", new[] { Video("one", "start", "write") });
        var (pc, mac) = (new Pc("pc"), new Pc("mac"));
        pc.Write("start|a day of notes"); pc["one"].Goals[0].IsComplete = true; pc.Save();
        var macs = JsonSerializer.Deserialize<List<Project>>(JsonSerializer.Serialize(mac.Projects))!;
        macs[0].NotesPlainText += "\nfrom the train";
        macs[0].Edits = Edits.Add(macs[0].Edits, "mac");
        File.WriteAllText(At("projects.json"), JsonSerializer.Serialize(macs));
        pc.Look();
        Check(pc.Notes.Contains("a day of notes") && pc.Notes.Contains("from the train") && pc["one"].Goals[0].IsComplete, $"an old copy coming in late takes nothing away ({pc.Notes})");
        var reopened = new Pc("pc");
        Check(reopened.Notes.Contains("a day of notes") && reopened.Notes.Contains("from the train"), "and the file has it all again");

        // An older file put back by the drive, with nothing new in it.
        var old = File.ReadAllText(At("projects.json"));
        pc.Write(pc.Notes + "|the last line");
        File.WriteAllText(At("projects.json"), old);
        pc.Look();
        Check(pc.Notes.EndsWith("the last line") && new Pc("mac").Notes.EndsWith("the last line"), "an old file is put right again");

        // A file that's cut off.
        File.WriteAllText(At("projects.json"), "[{\"Name\":");
        pc.Look();
        Check(pc.Notes.EndsWith("the last line") && new Pc("mac").Notes.EndsWith("the last line"), "and so is a damaged one");
        File.WriteAllText(At("projects.json"), $"[{{\"Id\":\"{pc.Projects[0].Id}\",\"Goals\":null,\"Notes\":null,\"Edits\":{{\"mac\":99}}}},null]");
        pc.Look();
        Check(pc.Notes.EndsWith("the last line") && new Pc("mac").Notes.EndsWith("the last line"), "and one with nonsense in it");
        foreach (var copy in Directory.GetFiles(_folder, "*.damaged-*")) File.Delete(copy);
    }

    // ---------- The other computer still has a version from before the counts ----------

    static void OldVersions()
    {
        Fresh("projects.json", new[] { Video("one", "start", "write", "film"), Video("two", "x") });
        var old = OldVersion(); // open since then, on the Mac
        var pc = new Pc("pc");
        pc.Write("start|typed on the pc"); pc["one"].Name = "first"; pc["first"].Goals[0].IsComplete = true; pc.Save();

        old[1].NotesPlainText = "x\ny"; OldVersionSaves("projects.json", old);
        pc.Look();
        Check(pc.Notes == "start|typed on the pc" && pc["first"].Goals[0].IsComplete, "an old version's save takes nothing away here");
        Same(pc["two"].NotesPlainText!, "x\ny", "and what's new in it comes in");
        var file = OldVersion();
        Check(file[0].NotesPlainText!.EndsWith("typed on the pc") && file[1].NotesPlainText == "x\ny", "the file has both again");

        // Typing over there, saved every second and a half, while the PC has lines of its own the Mac never sees.
        foreach (var typed in new[] { "I am", "I am wri", "I am writing", "I am writing a line" }) { old[0].NotesPlainText = "start\n" + typed; OldVersionSaves("projects.json", old); pc.Look(); }
        Same(pc.Notes, "start|I am writing a line|typed on the pc", "a line being typed there comes in once");
        foreach (var typed in new[] { "x\ny\nz", "x\ny", "x\ny\nzebra" }) { old[1].NotesPlainText = typed; OldVersionSaves("projects.json", old); pc.Look(); }
        Same(pc["two"].NotesPlainText!, "x\ny\nzebra", "where only the old version writes, the PC follows it");
        old[0].Goals[1].IsComplete = true; old.Add(Video("made there")); OldVersionSaves("projects.json", old); pc.Look();
        Check(pc["first"].Goals.All(g => g.IsComplete) && pc.Projects.Count == 3, "its ticks and new videos come in");
        pc.Projects.Remove(pc["two"]); pc.Save(); OldVersionSaves("projects.json", old); pc.Look();
        Check(pc.Projects.Count == 2 && OldVersion().Count == 2, "a video deleted here stays deleted");
        pc.Write("start|typed on the pc"); OldVersionSaves("projects.json", old); pc.Look();
        Same(pc.Notes, "start|typed on the pc", "and so does a line");
    }

    // ---------- The day's plan ----------

    static void Days()
    {
        Fresh("daily.json", new[] { new DailyPlan { Date = Today, CarryOverHandled = true, Notes = "call mum", Goals = { new DailyGoal { Text = "edit" }, new DailyGoal { Text = "email" } } } });
        var (pc, mac) = (new Desk("pc"), new Desk("mac"));

        MyDay.Add(mac.Task("edit")!, Today); mac.Day.Notes += "\nideas from the mac"; mac.Save();
        pc.Task("email")!.Done = true; pc.Save();
        Check(MyDay.Has(pc.Task("edit")!, Today) && pc.Notes == "call mum|ideas from the mac" && pc.Told == 1, "My Day and notes from the Mac are kept when the PC saves");
        mac.Look();
        Check(mac.Task("email")!.Done && MyDay.Has(mac.Task("edit")!, Today), "and the Mac gets the PC's tick");

        pc.Add("render"); mac.Add("upload"); pc.Look();
        Same(pc.Tasks, "edit,email+,render,upload", "a task added on each is on both");
        mac.Day.Goals.Remove(mac.Task("render")!); mac.Save(); pc.Look();
        Same(pc.Tasks, "edit,email+,upload", "one deleted on the Mac is gone on the PC");
        MyDay.Remove(pc.Task("edit")!, Today); pc.Task("edit")!.Text = "edit the intro"; pc.Save(); mac.Look();
        Check(mac.Task("edit the intro") is { } renamed && !MyDay.Has(renamed, Today), "off My Day and renamed, there as well");

        // Both at once: the drive hands each the other's file only after its own save.
        var before = File.ReadAllText(At("daily.json"));
        pc.Task("upload")!.Due = Today; pc.Day.Notes += "\npc line"; pc.Save();
        File.WriteAllText(At("daily.json"), before); File.SetLastWriteTimeUtc(At("daily.json"), DateTime.UtcNow.AddMinutes(-3));
        mac.Task("upload")!.Starred = true; mac.Day.Notes += "\nmac line"; mac.Day.Goals.Remove(mac.Task("email")!); mac.Save();
        pc.Look(); mac.Look();
        Check(pc.Notes == mac.Notes && pc.Notes.Contains("pc line") && pc.Notes.Contains("mac line"), $"notes typed on both at once: both are there ({pc.Notes})");
        Check(pc.Task("upload") is { Starred: true } both && both.Due == Today && mac.Task("upload")!.Due == Today, "a task changed on both has both changes");
        Same(pc.Tasks + " / " + mac.Tasks, "edit the intro,upload / edit the intro,upload", "and one deleted meanwhile is gone");
        Check(Settles(pc.Look, mac.Look), "and then it's quiet");

        // Midnight. The PC is on and moves on to the new day; the Mac was asleep, and wakes up with yesterday on screen.
        Fresh("daily.json", new[] { new DailyPlan { Date = Yesterday, CarryOverHandled = true, Notes = "yesterday's", Goals = { new DailyGoal { Text = "done", Done = true }, new DailyGoal { Text = "open" } } } });
        mac = new Desk("mac", day: Yesterday);
        mac.Add("open too");
        var macs = File.ReadAllText(At("daily.json"));
        pc = new Desk("pc");
        Same(pc.Tasks, "open,open too", "a new day starts with what the last one left");
        mac.Look();
        Same(mac.Tasks, "done+", "which moves on from yesterday on the Mac as well");
        // The Mac wrote one more thing down before midnight, and that arrives after.
        var lateDay = JsonSerializer.Deserialize<List<DailyPlan>>(macs)!;
        lateDay[^1].Goals.Add(new DailyGoal { Text = "written at 23:59" }); lateDay[^1].Edits = Edits.Add(lateDay[^1].Edits, "mac");
        File.WriteAllText(At("daily.json"), JsonSerializer.Serialize(lateDay));
        pc.Look();
        Same(pc.Tasks, "open,open too,written at 23:59", "a task from last night that arrives late goes on today's list, once");
        Check(pc.Store.LoadAll().First(d => d.Date == Yesterday) is { Notes: "yesterday's" } y && y.Goals.Count == 1, "yesterday keeps its notes and what was done");
        mac = new Desk("mac");
        Same(mac.Tasks, "open,open too,written at 23:59", "opened the next day on the Mac, it's the same list");
        Check(Settles(pc.Look, mac.Look), "quiet after midnight");

        // Yesterday's note deleted from the list under today's.
        var past = pc.Store.LoadAll().First(d => d.Date == Yesterday); past.Notes = null; pc.Store.SaveDay(past); pc.Store.Flush(); mac.Look();
        Check(mac.Store.LoadAll().First(d => d.Date == Yesterday).Notes == null, "an earlier day's note deleted on the PC is gone on the Mac");
        var mark = SyncedFile.MarkOf(At("daily.json")); Thread.Sleep(20); pc.Save(); mac.Save();
        Check(mark == SyncedFile.MarkOf(At("daily.json")), "saving a day without a change doesn't write the file again");

        // An old version's copy: only what's new in it is taken.
        var old = JsonSerializer.Deserialize<List<DailyPlan>>(File.ReadAllText(At("daily.json")))!;
        pc.Day.Notes = "typed today on the pc"; MyDay.Add(pc.Task("open")!, Today); pc.Save();
        old[^1].Notes = "typed on the old one"; old[^1].Goals.Clear(); OldVersionSaves("daily.json", old);
        pc.Look();
        Check(pc.Notes.Contains("typed today on the pc") && pc.Notes.Contains("typed on the old one") && pc.Day.Goals.Count == 3 && MyDay.Has(pc.Task("open")!, Today), $"an old version's save doesn't clear the day ({pc.Notes})");
        old[^1].Goals.Add(new DailyGoal { Text = "written on the old one" }); OldVersionSaves("daily.json", old); pc.Look();
        Same(pc.Tasks, "open,open too,written at 23:59,written on the old one", "a task written down there comes in");
        pc.Day.Goals.Remove(pc.Task("written on the old one")!); pc.Save(); OldVersionSaves("daily.json", old); pc.Look();
        Check(pc.Task("written on the old one") == null, "and stays gone once it's deleted here");
    }

    static void DaysWithGoogle()
    {
        Fresh("daily.json", new[] { new DailyPlan { Date = Today, CarryOverHandled = true, Goals = { new DailyGoal { Text = "edit", TaskId = "T1" }, new DailyGoal { Text = "email", TaskId = "T2" } } } });
        var (pc, mac) = (new Desk("pc", google: true), new Desk("mac", google: true));
        // Each gets the tasks from Google itself, with ids of its own.
        foreach (var g in mac.Day.Goals) g.Id = Guid.NewGuid().ToString();
        mac.Save();
        var edit = pc.Task("edit")!; var id = edit.Id;

        MyDay.Add(mac.Task("edit")!, Today); mac.Task("email")!.DueTime = "15:00"; mac.Save(); pc.Look();
        Check(MyDay.Has(pc.Task("edit")!, Today) && pc.Task("email")!.DueTime == "15:00", "Google: My Day and times come from the Mac");
        Same(pc.Tasks, "edit,email", "without a second copy of the tasks");
        pc.Task("edit")!.Text = "edit it"; pc.Task("email")!.Done = true; pc.Save(); // as Google says; the Mac hears it from Google too
        var told = mac.Told; mac.Look();
        Check(mac.Told == told && mac.Task("edit") != null, "the tasks themselves are left to Google");
        mac.Add("new", "T3"); MyDay.Add(mac.Task("new")!, Today); mac.Save(); pc.Look();
        Check(pc.Task("new") is { } made && MyDay.Has(made, Today), "a task just made on the Mac shows on the PC's My Day before Google brings it");
        mac.Add("not on Google yet"); pc.Look();
        Same(pc.Tasks, "edit it,email+,new", "one that isn't on Google yet waits for Google: made on both, there would be two");
        pc.Task("new")!.Starred = true; MyDay.Remove(pc.Task("new")!, Today); pc.Save(); mac.Look();
        Check(!MyDay.Has(mac.Task("new")!, Today) && mac.Task("not on Google yet") != null, "but it isn't lost on the Mac");
        pc.Day.Goals.Remove(pc.Task("new")!); pc.Save(); mac.Look(); pc.Look();
        Check(mac.Task("new") != null && pc.Task("new") == null, "a task gone from one list is Google's to take off the other");
        MyDay.Add(mac.Task("new")!, Today); MyDay.Add(mac.Task("email")!, Today); mac.Save(); pc.Look();
        Check(pc.Task("new") == null && MyDay.Has(pc.Task("email")!, Today), "and doesn't come back through the file");
        Check(Settles(pc.Look, mac.Look), "Google: and then it's quiet");

        var old = JsonSerializer.Deserialize<List<DailyPlan>>(File.ReadAllText(At("daily.json")))!;
        old[^1].Goals.Add(new DailyGoal { Text = "written on the old one" }); OldVersionSaves("daily.json", old); pc.Look(); pc.Look();
        Check(pc.Task("written on the old one") == null && File.ReadAllText(At("daily.json")).Split("written on the old one").Length == 2, "one an old version wrote down is kept in the file");
        Check(new Desk("pc", google: true).Task("written on the old one") != null, "and goes to Google the next time BijouHub opens");
    }

    // ---------- The notepad ----------

    static void Pad()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(At("notes.txt"), "milk\r\neggs");
        var (pc, mac) = (new NotesStore(), new NotesStore());
        pc.Load(); mac.Load();
        Same(pc.Save("milk\r\neggs\r\n"), "milk\r\neggs\r\n", "the notepad saves just what's typed");
        Same(mac.Save("milk\neggs\nbread").Replace("\r", ""), "milk\neggs\nbread", "and so does the other one");
        Check(pc.HasNews && !mac.HasNews, "which the first one notices");
        Same(pc.Save("milk\r\nbutter").Replace("\r", ""), "milk\nbread\nbutter", "typed in both: the new lines of both, without the one taken out");
        Same(mac.Load()!.Replace("\r", ""), "milk\nbread\nbutter", "and that's what's in the file");
    }

    // ---------- Closed while the drive was already gone ----------

    static void Leftovers()
    {
        Fresh("projects.json", new[] { Video("one", "start") });
        File.WriteAllText(At("daily.json"), JsonSerializer.Serialize(new[] { new DailyPlan { Date = Today, CarryOverHandled = true, Notes = "morning" } }));
        var (pc, desk) = (new Pc("pc"), new Desk("pc"));
        Directory.Move(_folder, _folder + "-away");
        pc.Projects[0].NotesPlainText = "start\nthe last thing I typed";
        pc.Store.Leave(pc.Projects);
        desk.Day.Notes = "morning\nand tonight"; desk.Save();
        var left = Directory.GetFiles(DataPaths.LocalDir, "unsaved-*").ToDictionary(f => f, File.ReadAllText);
        Check(left.Count == 2, "closed while the drive is gone, both files wait on this computer");
        Directory.Move(_folder + "-away", _folder);
        // The copies in this test are still running, and save after all in a moment. A closed BijouHub wouldn't: put it back as it was.
        Thread.Sleep(700);
        foreach (var (file, text) in left) File.WriteAllText(file, text);
        File.WriteAllText(At("projects.json"), JsonSerializer.Serialize(new[] { new Project { Id = pc.Projects[0].Id, Name = "one", NotesPlainText = "start\nfrom the mac", Edits = new() { ["mac"] = 1 } } }));
        File.WriteAllText(At("daily.json"), JsonSerializer.Serialize(new[] { new DailyPlan { Date = Today, CarryOverHandled = true, Notes = "morning" } }));
        var (next, nextDesk) = (new Pc("pc"), new Desk("pc"));
        Check(next.Notes.Contains("the last thing I typed") && next.Notes.Contains("from the mac"), $"what couldn't be saved on closing goes in the next time ({next.Notes})");
        Same(nextDesk.Notes, "morning|and tonight", "the day's notes too");
        Check(new Pc("mac").Notes == next.Notes && Directory.GetFiles(DataPaths.LocalDir, "unsaved-*").Length == 0, "and then it's in the file, and not kept twice");
    }

    // ---------- Anything, in any order ----------

    // Two computers and a drive that brings files late, swaps them or drops one of two saves. Whatever was written and
    // never deleted has to be on both in the end, and nothing twice.
    static void Random()
    {
        var lost = 0; var twice = 0; var different = 0; var restless = 0;
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            Fresh("projects.json", new[] { Video("one", "start") });
            File.WriteAllText(At("daily.json"), JsonSerializer.Serialize(new[] { new DailyPlan { Date = Today, CarryOverHandled = true, Notes = "start" } }));
            var google = seed % 3 == 0;
            var pcs = new[] { new Pc("pc"), new Pc("mac") };
            var desks = new[] { new Desk("pc", google), new Desk("mac", google) };
            var written = new List<string>(); var dayLines = new List<string>(); var steps = new List<string>(); var tasks = new List<string>();
            var kept = new Queue<string>();
            for (var move = 0; move < 24; move++)
            {
                var who = random.Next(2); var (pc, desk) = (pcs[who], desks[who]);
                var word = $"{(who == 0 ? "pc" : "mac")}{move}";
                switch (random.Next(8))
                {
                    case 0: pc.Projects[0].NotesPlainText += "\n" + word; pc.Save(); written.Add(word); break;
                    case 1: pc.Projects[0].NotesPlainText = word + "\n" + pc.Projects[0].NotesPlainText; pc.Save(); written.Add(word); break;
                    case 2: pc.Projects[0].Goals.Add(new Goal { Name = word }); pc.Save(); steps.Add(word); break;
                    case 3: desk.Day.Notes += "\n" + word; desk.Save(); dayLines.Add(word); break;
                    case 4: if (!google) { desk.Add(word); tasks.Add(word); } break;
                    case 5: pc.Look(); desk.Look(); break;
                    case 6: kept.Enqueue(File.ReadAllText(At("projects.json"))); break;
                    case 7 when kept.Count > 0: File.WriteAllText(At("projects.json"), kept.Dequeue()); break; // the drive brings an old one back
                }
            }
            for (var round = 0; round < 4; round++) foreach (var i in new[] { 0, 1 }) { pcs[i].Look(); desks[i].Look(); }
            foreach (var i in new[] { 0, 1 }) { pcs[i].Save(); desks[i].Save(); }
            for (var round = 0; round < 4; round++) foreach (var i in new[] { 0, 1 }) { pcs[i].Look(); desks[i].Look(); }
            foreach (var pc in pcs)
            {
                var lines = pc.Notes.Split('|');
                lost += written.Count(w => !lines.Contains(w)) + steps.Count(s => pc.Projects[0].Goals.All(g => g.Name != s));
                twice += lines.Length - lines.Distinct().Count() + pc.Projects[0].Goals.Count - pc.Projects[0].Goals.Select(g => g.Name).Distinct().Count();
            }
            foreach (var desk in desks)
            {
                var lines = desk.Notes.Split('|');
                lost += dayLines.Count(w => !lines.Contains(w)) + tasks.Count(t => desk.Task(t) == null);
                twice += lines.Length - lines.Distinct().Count() + desk.Day.Goals.Count - desk.Day.Goals.Select(g => g.Text).Distinct().Count();
            }
            if (pcs[0].Notes != pcs[1].Notes || desks[0].Notes != desks[1].Notes || desks[0].Tasks != desks[1].Tasks) different++;
            if (!Settles(pcs[0].Look, desks[0].Look, pcs[1].Look, desks[1].Look)) restless++;
        }
        Check(lost == 0 && twice == 0, $"60 days of anything in any order: nothing lost, nothing twice ({lost} lost, {twice} twice)");
        Check(different == 0 && restless == 0, $"and both computers end up the same, and quiet ({different} different, {restless} still writing)");
    }
}
