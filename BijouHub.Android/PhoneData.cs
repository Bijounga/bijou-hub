using System.Text.Json;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// A task added or ticked on the phone, waiting to reach Google Tasks.
public class TaskChange
{
    public DailyGoal Task { get; set; } = new();
    public bool IsNew { get; set; }
}

// What the phone knows: the last copy read from Drive and Google Tasks, and what has been done here
// that isn't there yet. The screens show them folded together, so an idea is there the moment it's
// added, with or without signal. Kept apart from the screens so widgets can use it without the app
// being open.
public class PhoneData
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly string _cacheFile = Path.Combine(DataPaths.LocalDir, "cache.json");

    private class Cache
    {
        public string? Projects { get; set; }
        public string? Channels { get; set; }
        public string Pad { get; set; } = "";
        public List<DailyGoal> Tasks { get; set; } = new();
        public string? Order { get; set; }
        public List<PhoneChange> Sent { get; set; } = new();
        public List<PhoneChange> Outbox { get; set; } = new();
        public List<TaskChange> TaskOutbox { get; set; } = new();
        public DateTime? Synced { get; set; }
    }

    private readonly Cache _cache;
    private readonly SemaphoreSlim _syncing = new(1);

    public List<Project> Projects { get; private set; } = new();
    public List<Channel> Channels { get; private set; } = new();
    public string Pad { get; private set; } = "";
    public List<DailyGoal> Tasks { get; private set; } = new();
    public DateTime? Synced => _cache.Synced;
    public int Waiting => _cache.Outbox.Count + _cache.TaskOutbox.Count;

    public PhoneData()
    {
        try
        {
            _cache = File.Exists(_cacheFile) ? JsonSerializer.Deserialize<Cache>(File.ReadAllText(_cacheFile)) ?? new Cache() : new Cache();
        }
        catch (JsonException)
        {
            _cache = new Cache();
        }
        Rebuild();
    }

    private void Save() => AtomicFile.WriteAllText(_cacheFile, JsonSerializer.Serialize(_cache));

    private static List<T> Read<T>(string? json) => json == null ? new List<T>() : JsonSerializer.Deserialize<List<T>>(json) ?? new List<T>();

    private void Rebuild()
    {
        Projects = Read<Project>(_cache.Projects);
        Channels = Read<Channel>(_cache.Channels);
        Pad = _cache.Pad;
        var order = TaskOrder.Parse(_cache.Order);
        foreach (var change in _cache.Sent.Concat(_cache.Outbox).OrderBy(c => c.When))
        {
            if (change.Kind == PhoneChange.Order) order = TaskOrder.Merge(order, change.Keys ?? new List<string>());
            else if (change.Kind == PhoneChange.Pad) Pad = PhoneInbox.MergePad(Pad, change.Base, change.Text ?? "");
            else PhoneInbox.Apply(Projects, change);
        }

        Tasks = _cache.Tasks.ToList();
        foreach (var change in _cache.TaskOutbox)
        {
            var at = Tasks.FindIndex(t => t.StableKey == change.Task.StableKey);
            if (at >= 0) Tasks[at] = change.Task;
            else Tasks.Add(change.Task);
        }
        // Starred above the rest, as on the computers.
        Tasks = TaskOrder.Sort(Tasks, t => t.StableKey, order).OrderBy(t => t.Starred ? 0 : 1).ToList();
    }

    public void Add(PhoneChange change)
    {
        _cache.Outbox.Add(change);
        Save();
        Rebuild();
    }

    public void AddTask(DailyGoal task)
    {
        _cache.TaskOutbox.Add(new TaskChange { Task = task, IsNew = true });
        Save();
        Rebuild();
    }

    public void Reorder(List<string> keys) => Add(new PhoneChange { Kind = PhoneChange.Order, Keys = keys });

    // A task made here is known by its own id until Google gives it one.
    private void Rename(string from, string to)
    {
        foreach (var keys in _cache.Outbox.Where(c => c.Keys != null).Select(c => c.Keys!))
        {
            var at = keys.IndexOf(from);
            if (at >= 0) keys[at] = to;
        }
    }

    public void TickTask(DailyGoal task, bool done)
    {
        task.Done = done;
        // Not on Google yet: the waiting "add" carries the tick with it.
        var waiting = _cache.TaskOutbox.FirstOrDefault(c => c.Task.StableKey == task.StableKey);
        if (waiting != null) waiting.Task = task;
        else _cache.TaskOutbox.Add(new TaskChange { Task = task });
        Save();
        Rebuild();
    }

    private async Task SendAsync(Drive drive, PhoneChange change)
    {
        await drive.SendAsync(change);
        _cache.Outbox.Remove(change);
        _cache.Sent.Add(change);
        Save();
    }

    // Sends what's waiting, then reads what the computers and Google have.
    public async Task SyncAsync(Drive drive, string token)
    {
        await _syncing.WaitAsync();
        try
        {
            // A new order waits until the tasks it names are on Google, under the names the computers know.
            foreach (var change in _cache.Outbox.Where(c => c.Kind != PhoneChange.Order).ToList())
                await SendAsync(drive, change);

            // The inbox before the files it feeds: a computer saves them before it deletes the inbox file.
            var sent = await drive.ReadInboxAsync();
            var projects = await drive.ReadProjectsAsync();
            var channels = await drive.ReadOptionalAsync("channels.json");
            var pad = await drive.ReadOptionalAsync("notes.txt") ?? "";
            var order = await drive.ReadOptionalAsync(TaskOrder.FileName);
            _cache.Sent = sent;
            _cache.Projects = projects;
            _cache.Channels = channels;
            _cache.Pad = pad;
            _cache.Order = order;
            Save();
            Rebuild();

            // Google Tasks last: if it fails, the videos and notes are already up to date.
            var client = new GoogleTasksClient(Http, _ => Task.FromResult(token), () => { });
            var google = new GoogleGoalsSync(client);
            foreach (var change in _cache.TaskOutbox.ToList())
            {
                var task = change.Task;
                var done = task.Done;
                if (change.IsNew && task.TaskId == null)
                {
                    await google.CreateAsync(task);
                    Rename(task.Id, task.TaskId!);
                }
                else if (task.TaskId != null && task.ListId != null) await client.UpdateTaskAsync(task.ListId, task.TaskId, completed: done);
                // Ticked again while it was on its way: it stays waiting, as a tick.
                if (task.Done == done) _cache.TaskOutbox.Remove(change);
                else change.IsNew = false;
                Save();
            }

            foreach (var change in _cache.Outbox.Where(c => c.Kind == PhoneChange.Order).ToList())
                await SendAsync(drive, change);

            _cache.Tasks = await google.FetchAsync(Projects.Select(p => (p.Id, p.Name)).ToList());
            _cache.Synced = DateTime.Now;
            Save();
            Rebuild();
        }
        finally
        {
            _syncing.Release();
        }
    }
}
