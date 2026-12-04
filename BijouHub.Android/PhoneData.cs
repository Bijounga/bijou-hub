using System.Text.Json;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Droid;

// What the phone knows: the last copy of the projects read from Drive, the changes a computer hasn't
// taken in yet, and the ones still waiting to be sent. The screens show all three folded together, so
// an idea is there the moment it's added, with or without signal. Kept apart from the screens so
// widgets can use it without the app being open.
public class PhoneData
{
    private readonly string _cacheFile = Path.Combine(DataPaths.LocalDir, "cache.json");

    private class Cache
    {
        public string? Projects { get; set; }
        public List<PhoneChange> Sent { get; set; } = new();
        public List<PhoneChange> Outbox { get; set; } = new();
        public DateTime? Synced { get; set; }
    }

    private readonly Cache _cache;
    private readonly SemaphoreSlim _syncing = new(1);

    public List<Project> Projects { get; private set; } = new();
    public DateTime? Synced => _cache.Synced;
    public int Waiting => _cache.Outbox.Count;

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

    private void Rebuild()
    {
        Projects = _cache.Projects == null ? new List<Project>() : JsonSerializer.Deserialize<List<Project>>(_cache.Projects) ?? new List<Project>();
        foreach (var change in _cache.Sent.Concat(_cache.Outbox).OrderBy(c => c.When))
            PhoneInbox.Apply(Projects, change);
    }

    public void Add(PhoneChange change)
    {
        _cache.Outbox.Add(change);
        Save();
        PhoneInbox.Apply(Projects, change);
    }

    // Sends what's waiting, then reads what the computers have.
    public async Task SyncAsync(Drive drive)
    {
        await _syncing.WaitAsync();
        try
        {
            foreach (var change in _cache.Outbox.ToList())
            {
                await drive.SendAsync(change);
                _cache.Outbox.Remove(change);
                _cache.Sent.Add(change);
                Save();
            }

            // The inbox before the projects: a computer saves projects.json before it deletes the inbox file.
            var sent = await drive.ReadInboxAsync();
            var projects = await drive.ReadProjectsAsync();
            _cache.Sent = sent;
            _cache.Projects = projects;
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
