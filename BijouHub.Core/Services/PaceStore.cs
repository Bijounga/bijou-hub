using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

// Paces live beside the projects and session history, so they follow the user between machines.
public class PaceStore
{
    private readonly string _filePath = Path.Combine(DataPaths.SyncDir, "paces.json");

    public List<TaskPace> Load()
    {
        var json = SyncedFile.ReadOrThrow(_filePath);
        try
        {
            return string.IsNullOrWhiteSpace(json)
                ? new List<TaskPace>()
                : JsonSerializer.Deserialize<List<TaskPace>>(json) ?? new List<TaskPace>();
        }
        catch (JsonException)
        {
            SyncedFile.KeepDamaged(_filePath);
            return new List<TaskPace>();
        }
    }

    public void Save(List<TaskPace> paces)
    {
        var json = JsonSerializer.Serialize(paces, new JsonSerializerOptions { WriteIndented = true });
        SyncedFile.Write(_filePath, json);
    }
}
