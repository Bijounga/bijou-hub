using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BijouHub.Models;

namespace BijouHub.Services;

// Daily goals/notes, one entry per day, in the sync folder alongside projects and session
// history so a day's plan follows the user between machines. Another computer with BijouHub open
// saves the same file, so nothing is saved over what that one has saved meanwhile until that's in
// here too (see PlanNews).
//
// Saves happen on every tick, star and edit, and the sync folder is often a cloud drive's
// virtual disk, so writes run on a background thread: the in-memory copy updates at once, the
// file catches up, and bursts of changes collapse into one write. Flush() waits for the last
// write (call it on exit).
public class DailyPlanStore
{
    private const int KeepDays = 120;
    // Compact: this file is rewritten on every tick and star, and goes up to the cloud each time.
    private static readonly JsonSerializerOptions WriteOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // A day as it goes in the file. What's on screen is a copy of its own.
    private sealed class Day
    {
        public required DailyPlan Plan;
        public string Json = ""; // when its changes were last counted
        public readonly PlanNews.Known Known = new();
    }

    private readonly string _filePath = Path.Combine(DataPaths.SyncDir, "daily.json");
    private readonly string _here;
    private readonly object _gate = new();
    private SortedDictionary<string, Day>? _days;
    private readonly HashSet<string> _had = new(); // every task there has been on this computer
    private SyncedFile.Mark? _seen; // the file as it was last read or written here
    private bool _unsaved, _taking, _leftover;
    private string? _pendingJson;
    private Task _writer = Task.CompletedTask;
    private bool _writing, _retrying;

    public DailyPlanStore(string? computer = null) => _here = computer ?? Edits.Here;

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd");

    // The tasks come from Google Tasks on this computer.
    public Func<bool> OnGoogle { get; set; } = () => false;

    // Called when a save finds that another computer has saved: TakeNews then lets it through.
    public Action? NewsFound { get; set; }

    // The day on screen, with everything typed so far: asked for before another computer's changes go in.
    public Func<DailyPlan?>? Shown { get; set; }

    // Called with the day on screen as it is once they're in.
    public Action<DailyPlan>? Taken { get; set; }

    // While this says so, the file is left as it is.
    public Func<bool>? Hold { get; set; }

    public List<DailyPlan> LoadAll()
    {
        lock (_gate) return Days().Values.Select(d => d.Plan).ToList();
    }

    public DailyPlan LoadDay(DateTime day)
    {
        var key = Key(day);
        lock (_gate) return Days().TryGetValue(key, out var known) ? OnScreen(known) : new DailyPlan { Date = key };
    }

    // What a new day starts with: every unfinished task from the last day that had any. Moved, not
    // copied, so a task is only ever open on the newest day: one deleted later doesn't come back, and
    // the file doesn't fill up with a copy of the whole list for every day. `today` is the day's plan
    // as loaded; it's marked, so opening BijouHub again that day takes nothing twice.
    public List<DailyGoal> TakeUnfinished(DailyPlan today)
    {
        lock (_gate)
        {
            var earlier = Days().Values.Where(d => string.CompareOrdinal(d.Plan.Date, today.Date) < 0).Reverse().ToList();
            var ids = today.Goals.Select(g => g.Id).Concat(today.Goals.Select(g => g.CarriedFromId).OfType<string>()).ToHashSet();
            var tasks = today.Goals.Select(g => g.TaskId).OfType<string>().ToHashSet();
            var taken = new List<DailyGoal>();

            void Take(DailyPlan plan, Func<DailyGoal, bool> which)
            {
                var open = plan.Goals.Where(g => !g.Done && which(g)).ToList();
                taken.AddRange(open.Where(g => ids.Add(g.Id) && (g.TaskId == null || tasks.Add(g.TaskId))));
                plan.Goals.RemoveAll(open.Contains);
            }

            if (!today.CarryOverHandled && earlier.FirstOrDefault(d => d.Plan.Goals.Count > 0) is { } previous) Take(previous.Plan, _ => true);
            // Tasks dated ahead used to wait in the day they were written down on, however long ago.
            foreach (var day in earlier) Take(day.Plan, g => g.TaskId == null && string.CompareOrdinal(g.Due, today.Date) >= 0);
            today.CarryOverHandled = true;
            DropOldCopies(earlier.Select(d => d.Plan).ToList());
            foreach (var day in earlier) Count(day);
            return taken;
        }
    }

    // Until 1.53 every day kept its own copy of every open task. The ones on Google are only copies
    // (Google has the task), and a stale one could show up on the calendar as still due. The file as
    // it was is kept once, on this computer.
    private void DropOldCopies(List<DailyPlan> earlier)
    {
        if (!earlier.Any(p => p.Goals.Any(IsOldCopy))) return;
        try
        {
            var backup = Path.Combine(DataPaths.LocalDir, "daily-before-1.53.json");
            if (!File.Exists(backup)) File.Copy(_filePath, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // no safe copy, no clearing out
        }
        foreach (var plan in earlier) plan.Goals.RemoveAll(IsOldCopy);
    }

    private static bool IsOldCopy(DailyGoal goal) => !goal.Done && goal.TaskId != null;

    public void SaveDay(DailyPlan plan)
    {
        bool news;
        lock (_gate)
        {
            Put(plan);
            foreach (var day in Days().Values) Count(day); // an earlier day may have been changed as well
            news = !_writing && SyncedFile.MarkOf(_filePath) is { } now && now != _seen;
            if (!news && (_unsaved || _pendingJson != null)) QueueWrite();
        }
        if (news) NewsFound?.Invoke();
    }

    // The file was written since it was last read or saved here: another computer's change has come in.
    public bool HasNews
    {
        get
        {
            var now = SyncedFile.MarkOf(_filePath);
            lock (_gate) return _days != null && now != null && now != _seen && !_writing;
        }
    }

    // See ProjectStore.Fetch.
    public void Fetch() => SyncedFile.Read(_filePath);

    // Puts in what another computer has saved.
    public void TakeNews()
    {
        if (!HasNews) return;
        DailyPlan? taken;
        lock (_gate)
        {
            TakeIn(out taken);
            if (_unsaved || _pendingJson != null) QueueWrite();
        }
        if (taken != null) Taken?.Invoke(taken);
    }

    private SortedDictionary<string, Day> Days()
    {
        if (_days != null) return _days;
        var mark = SyncedFile.MarkOf(_filePath);
        var json = SyncedFile.ReadOrThrow(_filePath);
        var days = new SortedDictionary<string, Day>(StringComparer.Ordinal);
        foreach (var plan in Parse(json) ?? new List<DailyPlan>()) days[plan.Date] = NewDay(plan);
        _seen = mark;
        _days = days;
        PutLeftoverIn();
        return days;
    }

    // What couldn't be saved the last time, because the drive was gone before BijouHub was.
    private void PutLeftoverIn()
    {
        if (!File.Exists(SyncedFile.LeftoverOf(_filePath))) return;
        try
        {
            var left = JsonSerializer.Deserialize<List<DailyPlan>>(File.ReadAllText(SyncedFile.LeftoverOf(_filePath))) ?? new List<DailyPlan>();
            PutTogether(left, Key(DateTime.Today), out _);
            _leftover = true;
            QueueWrite();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write("Couldn't put in what wasn't saved last time: " + e.Message);
        }
    }

    private Day NewDay(DailyPlan plan)
    {
        var day = new Day { Plan = plan, Json = JsonSerializer.Serialize(plan, WriteOptions) };
        day.Known.Start = PlanNews.Copy(plan);
        See(day);
        return day;
    }

    private List<DailyPlan>? Parse(string json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<List<DailyPlan>>(json);
        }
        catch (JsonException)
        {
            SyncedFile.KeepDamaged(_filePath);
            return null;
        }
    }

    private void See(Day day)
    {
        day.Known.Lines.UnionWith(NoteText.Keys(day.Plan.Notes));
        foreach (var task in day.Plan.Goals.Except(day.Known.Elsewhere)) _had.UnionWith(PlanNews.Keys(task));
    }

    private static DailyPlan OnScreen(Day day)
    {
        var plan = PlanNews.Copy(day.Plan);
        plan.Goals.RemoveAll(g => day.Known.Elsewhere.Any(e => e.Id == g.Id));
        return plan;
    }

    // A day as the app has it now.
    private void Put(DailyPlan plan)
    {
        if (!Days().TryGetValue(plan.Date, out var day)) Days()[plan.Date] = day = new Day { Plan = new DailyPlan { Date = plan.Date } };
        var now = PlanNews.Copy(plan);
        now.Edits = day.Plan.Edits;
        now.Goals.AddRange(day.Known.Elsewhere.Where(e => PlanNews.Find(now.Goals, e) == null));
        day.Plan = now;
        Count(day);
    }

    // Counts a day's change as made here, if it's one that counts.
    private void Count(Day day)
    {
        var json = JsonSerializer.Serialize(day.Plan, WriteOptions);
        if (json == day.Json) return;
        var google = OnGoogle();
        var before = day.Json.Length == 0 ? new DailyPlan() : JsonSerializer.Deserialize<DailyPlan>(day.Json)!;
        if (PlanNews.Print(before, google) != PlanNews.Print(day.Plan, google))
        {
            day.Plan.Edits = Edits.Add(day.Plan.Edits, _here);
            json = JsonSerializer.Serialize(day.Plan, WriteOptions);
        }
        day.Json = json;
        See(day);
        _unsaved = true;
    }

    // Puts what's in the file together with what's here. `taken` is the day on screen, if that's different now.
    private void TakeIn(out DailyPlan? taken)
    {
        taken = null;
        var mark = SyncedFile.MarkOf(_filePath);
        if (_taking || _writing || mark == null || mark == _seen || Hold?.Invoke() == true || SyncedFile.Read(_filePath) is not { } json) return; // next time
        if (Parse(json) is not { } there) // damaged or emptied: what's here goes back in
        {
            _seen = mark;
            _unsaved = true;
            return;
        }

        _taking = true;
        try
        {
            var shown = Shown?.Invoke();
            if (shown != null) Put(shown);
            PutTogether(there, shown?.Date ?? Key(DateTime.Today), out taken);
        }
        catch (Exception e) // something odd in the file: what's here goes back in, and it's kept beside it
        {
            ErrorLog.Write("Couldn't put in the day another computer saved: " + e);
            SyncedFile.KeepDamaged(_filePath);
            _unsaved = true;
        }
        finally
        {
            _taking = false;
        }
        _seen = mark;
    }

    // `there` is what was saved elsewhere; `today` is the day on screen.
    private void PutTogether(List<DailyPlan> there, string today, out DailyPlan? taken)
    {
        var google = OnGoogle();
        var oldest = Key(DateTime.Today.AddDays(3 - KeepDays)); // the days about to go are left alone: the other computer's date may be ahead
        var late = new List<DailyGoal>();
        var changed = false;

        // The newest day first: a task that moved on to it isn't new in the day it came from.
        foreach (var other in there.OrderByDescending(p => p.Date, StringComparer.Ordinal))
        {
            var past = string.CompareOrdinal(other.Date, today) < 0;
            var arrived = new List<DailyGoal>(); // tasks that weren't here yet
            if (!Days().TryGetValue(other.Date, out var day))
            {
                if (string.CompareOrdinal(other.Date, oldest) < 0 && string.IsNullOrWhiteSpace(other.Notes)) continue;
                if (other.Edits != null) arrived.AddRange(other.Goals);
                Days()[other.Date] = day = new Day { Plan = other };
                day.Known.Start = PlanNews.Copy(other);
                changed |= other.Date == today;
            }
            else
            {
                var (different, missing) = PlanNews.Fold(day.Plan, other, day.Known, google, past, _had, arrived);
                _unsaved |= missing;
                changed |= different && other.Date == today;
                if (other.Edits == null && different) // what an old version added goes on to the others from here
                {
                    Count(day);
                    continue;
                }
            }
            day.Json = JsonSerializer.Serialize(day.Plan, WriteOptions);
            if (past && !google)
            {
                // Written down elsewhere on a day that's already over here: it goes on today's list, as it would have at
                // midnight. (Google brings its own tasks.)
                var open = arrived.Where(g => !g.Done).ToList();
                late.AddRange(open.Where(g => !PlanNews.Keys(g).Any(_had.Contains)));
                if (day.Plan.Goals.RemoveAll(open.Contains) > 0) Count(day);
            }
            See(day);
        }

        if (late.Count > 0 && Days().TryGetValue(today, out var now))
        {
            now.Plan.Goals.AddRange(late);
            Count(now);
            changed = true;
        }
        // A day that isn't in the file at all: it was saved by a copy that didn't have it yet.
        var dates = there.Select(p => p.Date).ToHashSet();
        _unsaved |= Days().Values.Any(d => !dates.Contains(d.Plan.Date) && (d.Plan.Goals.Count > 0 || d.Plan.Notes != null) && string.CompareOrdinal(d.Plan.Date, oldest) >= 0);
        taken = changed ? OnScreen(Days()[today]) : null;
    }

    private void QueueWrite()
    {
        // Old days are only useful for carry-over and a glance back; don't let the file grow forever.
        // One with notes stays: those can't be made again.
        var cutoff = Key(DateTime.Today.AddDays(-KeepDays));
        foreach (var old in Days().Values.Where(d => string.CompareOrdinal(d.Plan.Date, cutoff) < 0 && string.IsNullOrWhiteSpace(d.Plan.Notes)).ToList())
            Days().Remove(old.Plan.Date);

        _pendingJson = "[" + string.Join(",", Days().Values.Select(d => d.Json)) + "]";
        _unsaved = false;
        StartWriting();
    }

    private void StartWriting()
    {
        if (_writing) return; // it goes on with what's pending
        _writing = true;
        _writer = Task.Run(WritePending);
    }

    // Blocks until everything saved so far is on disk (or the attempt failed: then it waits on this computer).
    public void Flush()
    {
        Written();
        lock (_gate)
        {
            if (_pendingJson == null && !_unsaved) return;
            // The write failed, or there was something new in the file, which goes in first. Once more.
            TakeIn(out _);
            QueueWrite();
        }
        Written();
        lock (_gate)
        {
            if (_pendingJson == null) return;
            SyncedFile.KeepLeftover(_filePath, _pendingJson);
            _leftover = true;
        }

        void Written()
        {
            Task writer;
            lock (_gate) writer = _writer;
            try { writer.Wait(TimeSpan.FromSeconds(10)); }
            catch (AggregateException) { /* what it was writing is still pending */ }
        }
    }

    private void WritePending()
    {
        while (true)
        {
            string? json;
            lock (_gate)
            {
                json = _pendingJson;
                // Saved by another computer meanwhile: TakeNews puts that in first, and then saves again.
                if (json == null || (SyncedFile.MarkOf(_filePath) is { } now && now != _seen))
                {
                    _writing = false;
                    return;
                }
                _pendingJson = null;
            }

            try
            {
                AtomicFile.WriteAllText(_filePath, json);
                lock (_gate)
                {
                    // Already another length: something else has written it right after, and that's news again.
                    if (SyncedFile.MarkOf(_filePath) is { } mark && mark.Length == Encoding.UTF8.GetByteCount(json)) _seen = mark;
                    if (_leftover) SyncedFile.DropLeftover(_filePath);
                    _leftover = false;
                }
            }
            catch (Exception e)
            {
                if (e is not (IOException or UnauthorizedAccessException)) ErrorLog.Write("Couldn't save the day's plan yet: " + e.Message);
                // Drive busy or offline: keep it, unless something newer replaced it, and try again shortly.
                lock (_gate)
                {
                    _pendingJson ??= json;
                    _writing = false;
                    if (_retrying) return;
                    _retrying = true;
                }
                _ = RetryAsync();
                return;
            }
        }
    }

    private async Task RetryAsync()
    {
        await Task.Delay(SyncedFile.RetryAfter).ConfigureAwait(false);
        lock (_gate)
        {
            _retrying = false;
            if (_pendingJson != null) StartWriting();
        }
    }
}
