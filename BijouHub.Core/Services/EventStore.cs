using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

// Calendar events, kept in the sync folder with the rest of the user's data so they follow
// between machines. Small, so every change writes the whole file.
public class EventStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly string _filePath = Path.Combine(DataPaths.SyncDir, "events.json");
    private List<CalendarEvent>? _known; // as last read, with whatever has been changed in it since
    private DateTime _seen;

    // The file was written since it was last read or saved here: another computer's change has come in.
    public bool HasNews => !SyncedFile.IsWaiting(_filePath) && File.Exists(_filePath) && File.GetLastWriteTimeUtc(_filePath) != _seen;

    // What was known stays when the file can't be read right now, and HasNews keeps saying so until it can.
    public List<CalendarEvent> Load()
    {
        var written = File.GetLastWriteTimeUtc(_filePath);
        var json = _known == null ? SyncedFile.ReadOrThrow(_filePath) : SyncedFile.Read(_filePath);
        if (json == null) return _known!;
        try
        {
            if (json.Length > 0) _known = JsonSerializer.Deserialize<List<CalendarEvent>>(json);
        }
        catch (JsonException)
        {
            if (_known == null) SyncedFile.KeepDamaged(_filePath);
        }
        _seen = written;
        return _known ??= new List<CalendarEvent>();
    }

    public void Save(IEnumerable<CalendarEvent> events)
    {
        var ordered = events.OrderBy(e => e.Start).ToList();
        if (SyncedFile.Write(_filePath, JsonSerializer.Serialize(ordered, WriteOptions))) _seen = File.GetLastWriteTimeUtc(_filePath);
    }
}
