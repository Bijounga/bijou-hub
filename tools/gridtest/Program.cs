// Tests for the shared logic behind the calendar and My Day (no UI, no mouse): the time grid's drag
// gestures and overlap lanes, planning a day, what Home points at, and carrying tasks over midnight.
//   dotnet run --project tools/gridtest          everything
//   dotnet run --project tools/gridtest -- day   just planning the day and a video's steps (quick)
using System.Text.Json;
using BijouHub.Models;
using BijouHub.Services;

var scratch = Path.Combine(Path.GetTempPath(), "bijouhub-gridtest-" + Guid.NewGuid().ToString("N"));
Environment.SetEnvironmentVariable("BIJOUHUB_DATA_DIR", scratch); // before anything asks where the data lives
int fails = 0;
void Check(bool ok, string msg) { if (ok) Console.WriteLine("  ok    " + msg); else { Console.WriteLine("  FAIL  " + msg); fails++; } }

Morning.Run(Check);
StepEditing.Run(Check);
Notes.Run(Check);
if (args.Contains("day")) { Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : $"{fails} FAILED"); return; }

// 7 days, 700px wide (100px a day), 60px an hour (1px a minute), snap 15.
var g = new GridGeometry(7, 700, 60);
Check(g.DayAt(0) == 0 && g.DayAt(99.9) == 0 && g.DayAt(100) == 1 && g.DayAt(699) == 6 && g.DayAt(5000) == 6 && g.DayAt(-20) == 0, "pixels map to days (clamped)");
Check(g.MinuteAt(0) == 0 && g.MinuteAt(14) == 0 && g.MinuteAt(15) == 15 && g.MinuteAt(14, Snap.Up) == 15 && g.MinuteAt(8, Snap.Nearest) == 15 && g.MinuteAt(7, Snap.Nearest) == 0, "pixels snap to 15 minutes");
Check(g.MinuteAt(99999) == 1440 && g.MinuteAt(-5) == 0, "minutes clamp to the day");

// ---- Create by dragging: Tue (day 1) from 9:00 to 10:30
var none = new List<GridItem>();
var gest = new TimeGridGesture(g, none);
gest.Begin(150, 9 * 60 + 2);
Check(gest.Move(151, 9 * 60 + 3) == null, "a tiny wobble isn't a drag");
var s = gest.Move(160, 10 * 60 + 25)!;
Check(s.Kind == GestureKind.Create && s.Day == 1 && s.StartMinute == 540 && s.EndMinute == 630, "dragging down makes 9:00-10:30");
var r = gest.End(160, 10 * 60 + 25);
Check(r.Kind == GestureKind.Create && r.StartMinute == 540 && r.EndMinute == 630, "release creates it");
gest.Begin(150, 9 * 60 + 2);
s = gest.Move(150, 8 * 60 + 40)!;
Check(s.StartMinute == 480 + 30 && s.EndMinute == 555, "dragging up from 9:00 makes 8:30-9:15 (anchor cell kept)");
gest.Cancel();
// drag sideways to another day does not change the day
gest.Begin(150, 600); s = gest.Move(450, 660)!; Check(s.Day == 1, "a create drag stays on its day");
gest.Cancel();
// click on empty space: one hour
gest.Begin(250, 14 * 60 + 5);
r = gest.End(250, 14 * 60 + 5);
Check(r.Kind == GestureKind.Create && r.Day == 2 && r.StartMinute == 840 && r.EndMinute == 900, "clicking empty space makes a one-hour block");
gest.Begin(250, 23 * 60 + 50); r = gest.End(250, 23 * 60 + 50);
Check(r.StartMinute == 1380 && r.EndMinute == 1440, "a click near midnight stays inside the day");

// ---- Existing events: move, resize, click
var items = new List<GridItem> { new("e1", 2, 600, 660) , new("e2", 4, 600, 720) }; // Wed 10-11, Fri 10-12
var gi = new TimeGridGesture(g, items);
Check(gi.HitTest(250, 630, out var hit) == GridTarget.Body && hit!.Id == "e1", "the middle of a block is its body");
Check(gi.HitTest(250, 657, out hit) == GridTarget.ResizeHandle && hit!.Id == "e1", "its bottom edge is the resize handle");
Check(gi.HitTest(250, 700, out hit) == GridTarget.Empty, "below it is empty");
Check(gi.HitTest(150, 630, out hit) == GridTarget.Empty, "another day's column is empty");
gi.Begin(250, 630); r = gi.End(250, 630);
Check(r.Kind == GestureKind.Click && r.Id == "e1", "click on a block opens it");
gi.Begin(250, 630); s = gi.Move(250, 690)!; r = gi.End(250, 690);
Check(r.Kind == GestureKind.Move && r.Id == "e1" && r.Day == 2 && r.StartMinute == 660 && r.EndMinute == 720, "dragging a block down an hour moves it (length kept)");
gi.Begin(250, 630); s = gi.Move(450, 630 - 7)!; // sideways two days, up 7px (snaps to 0)
Check(s.Kind == GestureKind.Move && s.Day == 4 && s.StartMinute == 600, "dragging across moves it to another day");
gi.Cancel();
gi.Begin(250, 630); s = gi.Move(250, 10)!; Check(s.StartMinute == 0 && s.EndMinute == 60, "can't be dragged above midnight");
gi.Begin(250, 630); s = gi.Move(250, 5000)!; Check(s.EndMinute == 1440 && s.StartMinute == 1380, "or below it");
gi.Cancel();
gi.Begin(250, 657); s = gi.Move(250, 735)!; r = gi.End(250, 735);
Check(r.Kind == GestureKind.Resize && r.Id == "e1" && r.StartMinute == 600 && r.EndMinute == 735, "dragging the bottom edge resizes it");
gi.Begin(250, 657); s = gi.Move(250, 590)!; Check(s.EndMinute == 615, "it can't shrink below one snap");
gi.Cancel();
gi.Begin(150, 100); gi.Cancel(); r = gi.End(150, 100); Check(r.Kind == GestureKind.None, "a cancelled gesture does nothing");

// ---- Lanes
var lanes = TimeGridLanes.Pack(new List<(int, int)> { (600, 660), (630, 720), (720, 780), (600, 615) });
Check(lanes[0].Lane == 0 && lanes[1].Lane == 1 && lanes[0].Lanes == 2 && lanes[3].Lane == 1 && lanes[1].Lanes == 2, "overlapping blocks take side-by-side lanes");
Check(lanes[2].Lane == 0 && lanes[2].Lanes == 1, "a block after them gets the full width again");
var one = TimeGridLanes.Pack(new List<(int, int)> { (0, 60) });
Check(one[0] == (0, 1), "a lone block is full width");

// ---- Side-by-side hit testing
var shared = new List<GridItem> { new("a", 0, 600, 660, 0, 2), new("b", 0, 600, 660, 1, 2) };
var gs = new TimeGridGesture(g, shared);
gs.HitTest(20, 630, out hit); Check(hit!.Id == "a", "left lane is the first block");
gs.HitTest(80, 630, out hit); Check(hit!.Id == "b", "right lane is the second");

// ---- My Day
var today = "2026-12-24";
DailyGoal Task(string text, string? due = null, bool star = false, string? myDay = null) => new() { Text = text, Due = due, Starred = star, MyDay = myDay };
var plain = Task("plain"); var dueToday = Task("due today", today); var late = Task("late", "2026-12-20");
var starred = Task("starred", star: true); var yesterdays = Task("yesterday's", myDay: "2026-12-23"); var later = Task("later", "2026-12-30");
var tasks = new List<DailyGoal> { plain, dueToday, late, starred, yesterdays, later };
Check(!MyDay.Has(plain, today) && MyDay.Has(dueToday, today) && !MyDay.Has(yesterdays, today), "My Day starts with only what's due today");
Check(string.Join(",", MyDay.Suggest(tasks, today).Select(x => x.Goal.Text)) == "late,yesterday's,starred,plain", "suggestions: overdue, unfinished, starred, the rest; later ones wait");
MyDay.Add(plain, today); Check(MyDay.Has(plain, today) && !MyDay.Has(plain, "2026-12-25"), "picked for today, gone tomorrow");
MyDay.Remove(dueToday, today); Check(!MyDay.Has(dueToday, today) && dueToday.Due == today, "taking off a due task keeps its date");
MyDay.Add(dueToday, today); Check(MyDay.Has(dueToday, today), "and it can go back on");
MyDay.Remove(plain, today); Check(!MyDay.Has(plain, today) && plain.NotMyDay == null, "taking off an undated one leaves nothing behind");
MyDay.Add(later, today); Check(MyDay.Has(later, today), "a task dated later can be done today");
var finished = Task("finished"); finished.Done = true;
Check(MyDay.Progress(tasks.Append(finished), today) == (1, 3), "progress counts anything finished today");

// ---- Planning a day
DateTime At(int h, int m = 0) => new(2026, 12, 24, h, m, 0);
CalendarEvent Ev(int h, int m, int h2, int m2, string title = "e") => new() { Title = title, Start = At(h, m), End = h2 == 24 ? At(0).AddDays(1) : At(h2, m2) };
Check(DayPlanner.NextFree(new List<CalendarEvent>(), At(9, 7)) == (At(9, 15), At(10, 15)), "an empty day: the next quarter hour");
var busy = new List<CalendarEvent> { Ev(9, 0, 10, 30), Ev(11, 0, 12, 0), Ev(12, 0, 13, 0) };
Check(DayPlanner.NextFree(busy, At(9, 7)) == (At(13), At(14)), "a gap too short for an hour is skipped");
Check(DayPlanner.NextFree(busy, At(9, 7), 30) == (At(10, 30), At(11)), "but fits half an hour");
Check(DayPlanner.NextFree(new List<CalendarEvent> { Ev(9, 0, 23, 15) }, At(9)) == (At(23, 15), At(0).AddDays(1)), "late: whatever is left before midnight");
Check(DayPlanner.NextFree(new List<CalendarEvent> { Ev(0, 0, 24, 0) }, At(9)) == null, "a full day has no room");
Check(DayPlanner.NextFree(new List<CalendarEvent> { Ev(9, 0, 12, 0), Ev(10, 0, 10, 30) }, At(9)) == (At(12), At(13)), "a block inside another doesn't open a gap");
Check(DayPlanner.Current(busy, At(9, 30))?.Start == At(9) && DayPlanner.Current(busy, At(10, 30)) == null, "on now: from its start until its end");
Check(DayPlanner.Next(busy, At(9, 30))?.Start == At(11), "next: the one after");
Check(DayPlanner.Starting(busy, At(8, 59), At(9)).Count == 1 && DayPlanner.Starting(busy, At(9), At(9, 1)).Count == 0, "a start is announced once");
var first = Task("first"); var second = Task("second"); var timed = Task("timed"); timed.DueTime = "15:00"; var third = Task("third");
var fit = DayPlanner.FitIn(new[] { first, second, timed, third }, new[] { Ev(11, 0, 12, 0) }, At(9, 7), _ => "#123456");
Check(string.Join(",", fit.Select(b => $"{b.Title} {b.Start:H:mm}-{b.End:H:mm}")) == "first 9:15-10:15,second 12:00-13:00,third 13:15-14:15", "a whole list fits in around what's there, with room to breathe");
Check(DayPlanner.FitIn(new[] { first, second }, fit, At(9, 7), _ => "#123456").Count == 0, "fitting in twice adds nothing twice");
Check(DayPlanner.FitIn(new[] { Task("a"), Task("b"), Task("c") }, new List<CalendarEvent>(), At(21, 50), _ => "#123456").Count == 2, "late at night it stops at midnight");
var linked = DayPlanner.Block(plain, At(9), At(10), "#123456"); var oldKey = plain.StableKey; plain.TaskId = "google-1";
Check(linked.TaskKey == oldKey && DayPlanner.Rekey(new[] { linked }, oldKey, plain.StableKey) && linked.TaskKey == "google-1", "a block follows its task onto Google");
Check(linked.Clone().TaskKey == "google-1", "copying a block keeps its task");

// ---- What Home points at
var video = new Project { Name = "Video", IsMain = true }; video.Goals.Add(new Goal { Name = "Script" });
var none2 = new List<DailyGoal>(); var noEvents = new List<CalendarEvent>(); var noProjects = new List<Project>();
Check(NextUp.Pick(none2, noEvents, noProjects, At(9)).Kind == NextUpKind.Nothing, "nothing anywhere: says so");
var np = NextUp.Pick(none2, noEvents, new List<Project> { video }, At(9)); Check(np.Kind == NextUpKind.Project && np.Title == "Script" && np.Detail == "Video", "nothing picked: the main video's next step");
Check(NextUp.Pick(none2, noEvents, new List<Project> { video }, At(9), new List<Project>()).Kind == NextUpKind.Nothing, "only the videos it's given are offered");
var picked = Task("picked", myDay: today); np = NextUp.Pick(new List<DailyGoal> { Task("x"), picked }, new List<CalendarEvent> { Ev(13, 0, 14, 0, "Lecture") }, new List<Project> { video }, At(9));
Check(np.Kind == NextUpKind.Task && np.Task == picked && np.Then == "1:00 PM  Lecture" && np.Minutes(At(9)) == null, "a picked task, and what comes after");
var laterBlock = DayPlanner.Block(picked, At(13), At(14), "#123456"); var other = Task("other", myDay: today); var lecture = Ev(16, 0, 17, 0, "Lecture");
np = NextUp.Pick(new List<DailyGoal> { picked, other }, new List<CalendarEvent> { laterBlock }, noProjects, At(9));
Check(np.Task == other && np.Then == "1:00 PM  picked", "a task with its own time later waits for it while there's another");
np = NextUp.Pick(new List<DailyGoal> { picked }, new List<CalendarEvent> { laterBlock, lecture }, noProjects, At(9));
Check(np.Task == picked && np.Detail == "Planned for 1:00 PM" && np.Then == "4:00 PM  Lecture", "alone it's offered anyway, with its time, and what follows isn't itself");
var block = DayPlanner.Block(picked, At(9), At(10), "#123456"); np = NextUp.Pick(new List<DailyGoal> { picked }, new List<CalendarEvent> { block }, noProjects, At(9, 20));
Check(np.Kind == NextUpKind.Block && np.Task == picked && np.Minutes(At(9, 20)) == 40, "a block on now wins, with the time left in it");
picked.Done = true; np = NextUp.Pick(new List<DailyGoal> { picked }, new List<CalendarEvent> { block }, noProjects, At(9, 20));
Check(np.Kind == NextUpKind.Nothing && np.DayDone, "once its task is done, the block is over");

// ---- Over midnight
var store = new DailyPlanStore();
DailyGoal Google(string id, bool done = false) => new() { Text = id, TaskId = id, Done = done };
store.SaveDay(new DailyPlan { Date = "2026-12-21", Goals = { Google("a"), Google("b"), Google("w", true) } });
store.SaveDay(new DailyPlan { Date = "2026-12-22", Goals = { Google("a"), Google("b"), new DailyGoal { Text = "mine" } } });
var tomorrow = store.LoadDay(new DateTime(2026, 12, 24));
var moved = store.TakeUnfinished(tomorrow);
Check(string.Join(",", moved.Select(g => g.Text)) == "a,b,mine", "a new day starts with everything unfinished");
tomorrow.Goals = moved; store.SaveDay(tomorrow); store.Flush();
var again = new DailyPlanStore();
var reopened = again.LoadDay(new DateTime(2026, 12, 24));
Check(reopened.Goals.Count == 3 && again.TakeUnfinished(reopened).Count == 0, "opening again that day takes nothing twice");
Check(again.LoadAll().Where(p => p.Date != "2026-12-24").SelectMany(p => p.Goals).All(g => g.Done) && again.LoadAll()[0].Goals.Count == 1, "earlier days keep only what was finished");
Check(File.Exists(Path.Combine(scratch, "daily-before-1.53.json")), "the file as it was is kept");
var mine = new DailyPlan { Date = "2026-12-25", Goals = { Google("a") } };
Check(string.Join(",", again.TakeUnfinished(mine).Select(g => g.Text)) == "b,mine", "a task already there isn't added again");
store = new DailyPlanStore();
store.SaveDay(new DailyPlan { Date = "2026-12-10", Goals = { new DailyGoal { Text = "trip", Due = "2026-12-30" }, new DailyGoal { Text = "stale" } } }); store.Flush();
Check(string.Join(",", store.TakeUnfinished(new DailyPlan { Date = "2026-12-26", CarryOverHandled = true }).Select(g => g.Text)) == "trip", "a task dated ahead comes along from any day, an old undated one stays put");
var ticked = new DailyGoal { Text = "edit", Done = true, CompletedAt = At(10) };
var dayEntries = ActivityCalendar.Build(new[] { ticked }, new List<DailyPlan>(), new List<SessionRecord>(), new[] { DayPlanner.Block(ticked, At(9), At(10), "#123456") }, _ => null, At(0), At(0), At(11));
Check(dayEntries.Count == 1 && dayEntries[0].Kind == ActivityKind.Event && dayEntries[0].Finished, "a finished task with a block shows once, as its block, ticked");
var chain = ActivityCalendar.DistinctGoals(new[] { new DailyGoal { Id = "2", CarriedFromId = "1" } }, new[] { new DailyPlan { Date = "2026-12-23", Goals = { new DailyGoal { Id = "1" } } } });
Check(chain.Count() == 1, "a carried-over task counts once on the calendar");
var bars = TimelineModel.Build(new[] { new DailyGoal { Text = "was done", Done = true, CreatedAt = At(8), CompletedAt = At(10) }, new DailyGoal { Text = "is open", CreatedAt = At(9), Due = "2026-12-30" } },
    new List<DailyPlan>(), new List<SessionRecord>(), new List<CalendarEvent>(), _ => null, At(0).AddDays(-14), At(0).AddDays(60), At(11));
Check(string.Join(",", bars.First(s => s.Title == "Tasks").Rows.Select(r => r.Bars[0].Label)) == "is open,was done", "the timeline lists what's open before what's finished");

// ---- The sync folder drops out for a moment (Google Drive restarting), or a file in it is locked
SyncedFile.RetryAfter = TimeSpan.FromMilliseconds(200);
var cloud = Path.Combine(scratch, "cloud"); // a folder of its own, as a chosen one is
Directory.CreateDirectory(cloud);
new AppSettingsStore().Save(new AppSettings { DataFolderPath = cloud });
List<T> InFile<T>(string file) => JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(cloud, file)))!;
void Rename(string from, string to) => Until(() => { try { Directory.Move(from, to); return true; } catch (IOException) { return false; } }, 5); // a save may just be going through
void WhileGone(Action act) { Rename(cloud, cloud + "-gone"); try { act(); } finally { Rename(cloud + "-gone", cloud); } }
bool Throws(Action act) { try { act(); return false; } catch (IOException) { return true; } }
void WhileLocked(string file, Action act)
{
    using var held = new FileStream(Path.Combine(cloud, file), FileMode.Open, FileAccess.Read, FileShare.None);
    act();
}
bool Until(Func<bool> done, double seconds) { var end = DateTime.UtcNow.AddSeconds(seconds); while (!done()) { if (DateTime.UtcNow > end) return false; Thread.Sleep(50); } return true; }

DailyPlan Day(int back, string notes) => new() { Date = DailyPlanStore.Key(DateTime.Today.AddDays(-back)), Notes = notes };
store = new DailyPlanStore();
foreach (var back in new[] { 3, 2, 1 }) store.SaveDay(Day(back, "notes " + back));
store.Flush();
WhileGone(() => { store.LoadAll(); store.SaveDay(Day(0, "typed while it was gone")); store.Flush(); });
store.Flush();
var days = InFile<DailyPlan>("daily.json");
Check(days.Count == 4 && days[0].Notes == "notes 3" && days[3].Notes == "typed while it was gone", $"every day's notes are still there after the folder was gone ({days.Count} of 4)");

CalendarEvent Block(string title, int hour) => new() { Title = title, Start = At(hour), End = At(hour + 1) };
var calendar = new EventStore();
calendar.Save(new[] { Block("one", 9), Block("two", 11) });
var events = calendar.Load();
void LookAgain() { if (calendar.HasNews) events = calendar.Load(); }
WhileGone(LookAgain);
Check(events.Count == 2, $"the calendar keeps its blocks while the folder is gone ({events.Count} of 2)");
LookAgain(); events.Add(Block("three", 14)); calendar.Save(events);
Check(InFile<CalendarEvent>("events.json").Count == 3, $"and one added after is saved with the rest ({InFile<CalendarEvent>("events.json").Count} of 3)");
File.SetLastWriteTimeUtc(Path.Combine(cloud, "events.json"), DateTime.UtcNow.AddMinutes(1)); // another computer's change has come in
WhileLocked("events.json", LookAgain);
Check(events.Count == 3, $"a locked calendar file isn't an empty calendar ({events.Count} of 3)");
Check(calendar.HasNews, "and it's looked at again once it's free");

SessionRecord Worked(string on) => new() { ModeName = on, StartTime = At(9), EndTime = At(10), ActiveSeconds = 3600 };
var log = new SessionLogService();
log.InsertSession(Worked("a")); log.InsertSession(Worked("b"));
WhileGone(() => { log.GetAll(); log.InsertSession(Worked("ended while it was gone")); });
log.InsertSession(Worked("after"));
Check(InFile<SessionRecord>("sessions.json").Count == 4, $"every session is still in the history ({InFile<SessionRecord>("sessions.json").Count} of 4)");
Check(log.HasSessionFrom(At(9)) && !log.HasSessionFrom(At(8)), "a session that was saved after all isn't recovered twice");

var videos = new ProjectStore();
Check(videos.Save(new List<Project> { new() { Name = "before" } }), "a video is saved straight away");
WhileGone(() =>
{
    Check(!videos.Save(new List<Project> { new() { Name = "before" }, new() { Name = "written while it was gone" } }), "a save says so when it can't go through");
    store.SaveDay(Day(0, "and so was this")); events.Add(Block("four", 16)); calendar.Save(events);
    Thread.Sleep(500);
});
Check(Until(() => InFile<Project>("projects.json").Count == 2, 3), "and goes through by itself once the folder is back: videos");
Check(Until(() => InFile<DailyPlan>("daily.json")[^1].Notes == "and so was this", 3), "the day's notes");
Check(Until(() => InFile<CalendarEvent>("events.json").Count == 4, 3), "and the calendar");
WhileGone(() => videos.Save(new List<Project> { new() { Name = "older" } }));
videos.Save(new List<Project> { new() { Name = "newer" } });
Thread.Sleep(600);
Check(InFile<Project>("projects.json").Single().Name == "newer", "an older save that was waiting never comes back over a newer one");

WhileGone(() => Check(Throws(() => new ProjectStore().Load()) & Throws(() => new DailyPlanStore().LoadAll()) & Throws(() => new EventStore().Load()), "opened while the folder is gone, it stops instead of starting empty"));
using (var release = new FileStream(Path.Combine(cloud, "projects.json"), FileMode.Open, FileAccess.Read, FileShare.None))
{
    new Thread(() => { Thread.Sleep(400); release.Dispose(); }).Start();
    Check(new ProjectStore().Load().Count == 1, "opened while a file is held for a moment, it waits for it");
}
WhileGone(() => Check(new AppSettingsStore().Load().DataFolderPath == cloud && DataPaths.SyncDir == cloud, "it still knows where its data lives"));
using (new FileStream(Path.Combine(scratch, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
    Check(new AppSettingsStore().Load().DataFolderPath == cloud, "settings that can't be read for a moment aren't the default ones");

foreach (var file in new[] { "daily.json", "events.json", "sessions.json", "paces.json", "playlists.json" }) File.WriteAllText(Path.Combine(cloud, file), "[{ \"cut off");
Check(log.GetAll().Count == 4 && calendar.Load().Count == 4 && store.LoadAll().Count == 4, "a damaged file doesn't replace what's in memory");
Check(new DailyPlanStore().LoadAll().Count == 0 && new EventStore().Load().Count == 0 && new SessionLogService().GetAll().Count == 0 && new PaceStore().Load().Count == 0 && new PlaylistStore().Load().Count == 0
    && Directory.GetFiles(cloud, "*.damaged-*").Length == 5, "opened with damaged files, it starts and keeps a copy of each");

store = new DailyPlanStore();
store.SaveDay(Day(300, "an idea from last winter")); store.SaveDay(new DailyPlan { Date = DailyPlanStore.Key(DateTime.Today.AddDays(-300 - 1)), Goals = { new DailyGoal { Text = "old", Done = true } } }); store.SaveDay(Day(0, "today")); store.Flush();
Check(string.Join("|", InFile<DailyPlan>("daily.json").Select(d => d.Notes)) == "an idea from last winter|today", "a day with notes is never cleared out, however old");

Directory.CreateDirectory(Path.Combine(cloud, PhoneInbox.FolderName));
var clip = new Project { Name = "video" };
File.WriteAllText(Path.Combine(cloud, PhoneInbox.FolderName, "1.json"), JsonSerializer.Serialize(new PhoneChange { Kind = PhoneChange.Note, ProjectId = clip.Id, Text = "from the phone" }));
int Left() => Directory.GetFiles(Path.Combine(cloud, PhoneInbox.FolderName)).Length;
PhoneInbox.TakeFrom(cloud, new[] { clip }, () => false);
Check(Left() == 1, "a change from the phone waits until the video is saved");
PhoneInbox.TakeFrom(cloud, new[] { clip }, () => true);
Check(Left() == 0 && clip.NotesPlainText == "from the phone", $"and is only added once ({clip.NotesPlainText?.Replace("\n", " / ")})");

// The history from before the sync folder: only for a folder that has none, never for one that's away.
using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(scratch, "sessions.db")}"))
{
    old.Open();
    var make = old.CreateCommand();
    make.CommandText = "CREATE TABLE Sessions (Id INTEGER, ModeName TEXT, StartTime TEXT, EndTime TEXT, ActiveSeconds INTEGER, IdleSeconds INTEGER, ProjectId TEXT, ProjectName TEXT, GoalId TEXT, GoalName TEXT, Note TEXT);"
        + "INSERT INTO Sessions VALUES (1, 'legacy', '2024-01-01 09:00', '2024-01-01 10:00', 3600, 0, NULL, NULL, NULL, NULL, NULL);";
    make.ExecuteNonQuery();
}
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
log = new SessionLogService(); log.InsertSession(Worked("mine"));
WhileGone(() => new SessionLogService());
Thread.Sleep(500);
Check(InFile<SessionRecord>("sessions.json").Single().ModeName == "mine", "the old history doesn't land on a newer one that was away");
File.Delete(Path.Combine(cloud, "sessions.json"));
Check(new SessionLogService().GetAll().Single().ModeName == "legacy", "and is brought in where there is none");
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

TwoComputers.Run(cloud, Check);

try { Directory.Delete(scratch, true); } catch (IOException) { }

Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : $"{fails} FAILED");
