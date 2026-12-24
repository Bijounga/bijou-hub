using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BijouHub.Models;

namespace BijouHub.Services;

// Daily goals/notes, one entry per day, in the sync folder alongside projects and session
// history so a day's plan follows the user between machines.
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

    private readonly string _filePath = Path.Combine(DataPaths.SyncDir, "daily.json");
    private readonly object _gate = new();
    private List<DailyPlan>? _cache;
    private (DateTime Written, long Length) _cacheKey;
    private string? _pendingJson;
    private Task _writer = Task.CompletedTask;
    private bool _retrying;

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd");

    public List<DailyPlan> LoadAll()
    {
        lock (_gate)
        {
            // Unwritten changes are newer than the file.
            if (_cache != null && (_pendingJson != null || !_writer.IsCompleted)) return _cache;

            // No file now that there was one: its folder is gone for a moment, so what's known stays.
            var info = new FileInfo(_filePath);
            var key = info.Exists ? (info.LastWriteTimeUtc, info.Length) : _cacheKey;
            if (_cache != null && key == _cacheKey) return _cache;

            var json = _cache == null ? SyncedFile.ReadOrThrow(_filePath) : SyncedFile.Read(_filePath);
            if (json == null) return _cache!;
            try
            {
                if (json.Length > 0) _cache = JsonSerializer.Deserialize<List<DailyPlan>>(json);
            }
            catch (JsonException)
            {
                if (_cache == null) SyncedFile.KeepDamaged(_filePath);
            }
            _cacheKey = key;
            return _cache ??= new List<DailyPlan>();
        }
    }

    public DailyPlan LoadDay(DateTime day)
    {
        var key = Key(day);
        return LoadAll().FirstOrDefault(p => p.Date == key) ?? new DailyPlan { Date = key };
    }

    // What a new day starts with: every unfinished task from the last day that had any. Moved, not
    // copied, so a task is only ever open on the newest day: one deleted later doesn't come back, and
    // the file doesn't fill up with a copy of the whole list for every day. `today` is the day's plan
    // as loaded; it's marked, so opening BijouHub again that day takes nothing twice.
    public List<DailyGoal> TakeUnfinished(DailyPlan today)
    {
        lock (_gate)
        {
            var earlier = LoadAll().Where(p => string.CompareOrdinal(p.Date, today.Date) < 0).OrderByDescending(p => p.Date, StringComparer.Ordinal).ToList();
            var ids = today.Goals.Select(g => g.Id).Concat(today.Goals.Select(g => g.CarriedFromId).OfType<string>()).ToHashSet();
            var tasks = today.Goals.Select(g => g.TaskId).OfType<string>().ToHashSet();
            var taken = new List<DailyGoal>();

            void Take(DailyPlan plan, Func<DailyGoal, bool> which)
            {
                var open = plan.Goals.Where(g => !g.Done && which(g)).ToList();
                taken.AddRange(open.Where(g => ids.Add(g.Id) && (g.TaskId == null || tasks.Add(g.TaskId))));
                plan.Goals.RemoveAll(open.Contains);
            }

            if (!today.CarryOverHandled && earlier.FirstOrDefault(p => p.Goals.Count > 0) is { } previous) Take(previous, _ => true);
            // Tasks dated ahead used to wait in the day they were written down on, however long ago.
            foreach (var plan in earlier) Take(plan, g => g.TaskId == null && string.CompareOrdinal(g.Due, today.Date) >= 0);
            today.CarryOverHandled = true;
            DropOldCopies(earlier);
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
        lock (_gate)
        {
            var all = LoadAll();
            all.RemoveAll(p => p.Date == plan.Date);
            all.Add(plan);

            // Old days are only useful for carry-over and a glance back; don't let the file grow forever.
            // One with notes stays: those can't be made again.
            var cutoff = Key(DateTime.Today.AddDays(-KeepDays));
            _cache = all.Where(p => string.CompareOrdinal(p.Date, cutoff) >= 0 || !string.IsNullOrWhiteSpace(p.Notes)).OrderBy(p => p.Date, StringComparer.Ordinal).ToList();

            // Serialized here, on the caller's thread, so the snapshot matches what's on screen.
            _pendingJson = JsonSerializer.Serialize(_cache, WriteOptions);
            if (_writer.IsCompleted) _writer = Task.Run(WritePending);
        }
    }

    // Blocks until everything saved so far is on disk (or the attempt failed).
    public void Flush()
    {
        Task writer;
        lock (_gate) writer = _writer;
        try { writer.Wait(TimeSpan.FromSeconds(10)); }
        catch { /* reported by the next save's retry */ }

        // A write that failed leaves its JSON pending; try once more, synchronously.
        WritePending();
    }

    private void WritePending()
    {
        while (true)
        {
            string? json;
            lock (_gate)
            {
                json = _pendingJson;
                _pendingJson = null;
            }
            if (json == null) return;

            try
            {
                AtomicFile.WriteAllText(_filePath, json);
                lock (_gate)
                {
                    var info = new FileInfo(_filePath);
                    if (_pendingJson == null) _cacheKey = (info.LastWriteTimeUtc, info.Length);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Drive busy or offline: keep it, unless something newer replaced it, and try again shortly.
                lock (_gate)
                {
                    _pendingJson ??= json;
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
            if (_pendingJson != null && _writer.IsCompleted) _writer = Task.Run(WritePending);
        }
    }
}
