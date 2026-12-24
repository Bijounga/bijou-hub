using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

public class ProjectStore
{
    private readonly string _filePath;

    public ProjectStore()
    {
        _filePath = System.IO.Path.Combine(DataPaths.SyncDir, "projects.json");
    }

    public List<Project> Load()
    {
        var json = SyncedFile.ReadOrThrow(_filePath);
        if (string.IsNullOrWhiteSpace(json))
            return new List<Project>();

        return JsonSerializer.Deserialize<List<Project>>(json) ?? new List<Project>();
    }

    // False: it can't be written right now, and is tried again until it is.
    public bool Save(List<Project> projects) =>
        SyncedFile.Write(_filePath, JsonSerializer.Serialize(projects, new JsonSerializerOptions { WriteIndented = true }));
}
