using System.Net;
using System.Text.Json;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// A task added, ticked, starred or deleted on the phone, waiting to reach Google Tasks.
public class TaskChange
{
    public DailyGoal Task { get; set; } = new();
    public bool IsNew { get; set; }
    public bool Delete { get; set; }
    public bool Retitle { get; set; }

    // Goes up with every change, so one made while this was on its way isn't forgotten.
    public int Version { get; set; }
}

// What the phone knows: the last copy read from Drive and Google Tasks, and what has been done here
// that isn't there yet. The screens show them folded together, so an idea is there the moment it's
// added, with or without signal. Kept apart from the screens so widgets can use it without the app
// being open.
public class PhoneData
{
    internal static HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static PhoneData? _shared;

    // One for the whole app. Turning the phone makes a new screen while the old one may still be
    // syncing; with a copy each, both would send the same new task, and Google would get it twice.
    public static PhoneData Shared => _shared ??= new PhoneData();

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

    internal PhoneData()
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
            if (change.Delete) Tasks.RemoveAll(t => t.StableKey == change.Task.StableKey);
            else Put(Tasks, change.Task);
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
        Edit(task, _ => { });
    }

    public void StarTask(DailyGoal task, bool starred)
    {
        task.Starred = starred;
        Edit(task, change => change.Retitle = true); // the star is part of the title on Google
    }

    public void DeleteTask(DailyGoal task) => Edit(task, change => change.Delete = true);

    // One waiting change per task: a later edit joins it (an unsent "add" carries a tick or a star).
    private void Edit(DailyGoal task, Action<TaskChange> edit)
    {
        var change = _cache.TaskOutbox.FirstOrDefault(c => c.Task.StableKey == task.StableKey);
        if (change == null) _cache.TaskOutbox.Add(change = new TaskChange());
        change.Task = task;
        edit(change);
        change.Version++;
        Save();
        Rebuild();
    }

    private static void Put(List<DailyGoal> tasks, DailyGoal task)
    {
        var at = tasks.FindIndex(t => t.StableKey == task.StableKey);
        if (at >= 0) tasks[at] = task;
        else tasks.Add(task);
    }

    private async Task SendTaskAsync(GoogleTasksClient client, GoogleGoalsSync google, TaskChange change)
    {
        var task = change.Task;
        var version = change.Version;
        try
        {
            if (change.Delete)
            {
                if (task.TaskId != null && task.ListId != null) await client.DeleteTaskAsync(task.ListId, task.TaskId);
            }
            else if (change.IsNew && task.TaskId == null)
            {
                await google.CreateAsync(task);
                change.IsNew = false;
                Rename(task.Id, task.TaskId!);
            }
            else if (task.TaskId != null && task.ListId != null)
            {
                await client.UpdateTaskAsync(task.ListId, task.TaskId,
                    title: change.Retitle ? GoogleGoalsSync.TitleOf(task) : null, completed: task.Done);
            }
        }
        // Deleted on another device meanwhile: nothing left to change, and it mustn't hold up the rest.
        catch (GoogleTasksException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone && !change.IsNew)
        {
            _cache.Tasks.RemoveAll(t => t.StableKey == task.StableKey);
            _cache.TaskOutbox.Remove(change);
            Save();
            return;
        }

        if (change.Version == version)
        {
            _cache.TaskOutbox.Remove(change);
            // Kept in what the phone knows, so it doesn't blink out if the read that follows fails
            // (and gets typed in a second time).
            if (change.Delete) _cache.Tasks.RemoveAll(t => t.StableKey == task.StableKey);
            else Put(_cache.Tasks, task);
        }
        Save();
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
                await SendTaskAsync(client, google, change);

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
