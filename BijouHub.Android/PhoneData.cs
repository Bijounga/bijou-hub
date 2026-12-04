using System.Collections.ObjectModel;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Droid;

// The videos shown on the phone. Until Google Drive is connected they are made-up samples kept on
// the phone only. Kept apart from the screens so widgets can use it without the app being open.
public class PhoneData
{
    private readonly ProjectStore _store = new();

    public List<Project> Projects { get; }

    public PhoneData()
    {
        Projects = _store.Load();
        if (Projects.Count == 0)
        {
            Projects = Samples();
            Save();
        }
    }

    public void Save() => _store.Save(Projects);

    public void AddGoal(Project project, string name)
    {
        project.Goals.Add(new Goal { Name = name, Weight = 100 });
        Save();
    }

    public void AddNote(Project project, string text)
    {
        project.Notes.Add(new ProjectNote { Text = text });
        Save();
    }

    private static List<Project> Samples() => new()
    {
        new Project
        {
            Name = "Sample: Boss Fight Video",
            Goals = new ObservableCollection<Goal>
            {
                new() { Name = "Script", Weight = 25, IsComplete = true },
                new() { Name = "Voiceover", Weight = 25 },
                new() { Name = "Edit", Weight = 50 }
            },
            Notes = new List<ProjectNote> { new() { Text = "Open on the loudest moment of the fight" } }
        },
        new Project
        {
            Name = "Sample: Horror Playthrough",
            Goals = new ObservableCollection<Goal> { new() { Name = "Record footage", Weight = 100 } }
        }
    };
}
