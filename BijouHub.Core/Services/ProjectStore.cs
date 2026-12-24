using System.IO;
using System.Text.Json;
using BijouHub.Models;

namespace BijouHub.Services;

// The videos (projects), kept in memory by the app and saved whole. Another computer with BijouHub open does the
// same, so nothing is saved over what that one has saved meanwhile until that's in here too (see ProjectNews).
public class ProjectStore
{
    private sealed record Removed(string Id, Dictionary<string, int>? Edits, DateTime When);

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _filePath = Path.Combine(DataPaths.SyncDir, "projects.json");
    private readonly string _removedPath = Path.Combine(DataPaths.SyncDir, "projects-deleted.json");
    private readonly string _here;
    private readonly Dictionary<string, ProjectNews.Known> _known = new();
    private readonly Dictionary<string, Removed> _removed = new(); // deleted here since BijouHub opened
    private bool _removedUnsaved;
    private bool _taking;
    private volatile SyncedFile.Mark? _seen; // the file as it was last read or written here

    public ProjectStore(string? computer = null) => _here = computer ?? Edits.Here;

    public ProjectNews.Format? Format { get; set; }

    // While this says so, the file is left as it is: a dialog with its own copy of a video is open.
    public Func<bool>? Hold { get; set; }

    // Called when a save finds that another computer has saved: TakeNews then lets it through.
    public Action? NewsFound { get; set; }

    // Called before another computer's changes go in: anything still only on screen has to be in its video by then.
    public Action? BeforeTaking { get; set; }

    // Called with the videos another computer changed, added or deleted, once they're in the list.
    public Action<List<Project>>? Taken { get; set; }

    // A video being worked on right now isn't taken away.
    public Func<Project, bool>? InUse { get; set; }

    public List<Project> Load()
    {
        var mark = SyncedFile.MarkOf(_filePath);
        var json = SyncedFile.ReadOrThrow(_filePath);
        var projects = string.IsNullOrWhiteSpace(json) ? new List<Project>() : JsonSerializer.Deserialize<List<Project>>(json) ?? new List<Project>();
        _seen = mark;
        _known.Clear();
        _removed.Clear();
        foreach (var project in projects) _known[project.Id] = new ProjectNews.Known(project);
        PutLeftoverIn(projects);
        return projects;
    }

    // On the way out. What can't be saved because the drive is already gone waits on this computer.
    public void Leave(IList<Project> projects)
    {
        TakeNews(projects);
        if (!Save(projects)) SyncedFile.KeepLeftover(_filePath, JsonSerializer.Serialize(projects, WriteOptions));
    }

    private void PutLeftoverIn(List<Project> projects)
    {
        if (!File.Exists(SyncedFile.LeftoverOf(_filePath))) return;
        try
        {
            var left = JsonSerializer.Deserialize<List<Project>>(File.ReadAllText(SyncedFile.LeftoverOf(_filePath))) ?? new List<Project>();
            var deleted = LoadRemoved();
            left.RemoveAll(p => projects.All(o => o.Id != p.Id) && deleted.Any(r => r.Id == p.Id && Edits.Knows(r.Edits, p.Edits)));
            var changed = new List<Project>();
            PutTogether(projects, left, changed);
            Count(projects);
            if (changed.Count > 0) Write(projects);
            if (!SyncedFile.IsWaiting(_filePath)) SyncedFile.DropLeftover(_filePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write("Couldn't put in what wasn't saved last time: " + e.Message);
        }
    }

    // The file was written since it was last read or saved here: another computer's change has come in.
    public bool HasNews => SyncedFile.MarkOf(_filePath) is { } now && now != _seen;

    // Reads the file and lets go of it again. A cloud drive fetches what's new in it then, which can take a moment:
    // done in the background first, taking it in doesn't hold up the screen.
    public void Fetch() => SyncedFile.Read(_filePath);

    // Puts in what another computer has saved. `projects` is the app's own list.
    public void TakeNews(IList<Project> projects)
    {
        if (!HasNews) return;
        var waiting = SyncedFile.IsWaiting(_filePath); // that's from before the news
        var changed = new List<Project>();
        if (TakeIn(projects, changed) | Count(projects) | waiting) Write(projects);
        if (changed.Count > 0) Taken?.Invoke(changed);
    }

    // False: it can't be written right now, and is tried again until it is.
    public bool Save(IList<Project> projects)
    {
        if (Count(projects) || SyncedFile.MarkOf(_filePath) == null || SyncedFile.IsWaiting(_filePath)) Write(projects);
        if (HasNews) NewsFound?.Invoke();
        return !SyncedFile.IsWaiting(_filePath);
    }

    private void Write(IList<Project> projects)
    {
        if (_removedUnsaved) SaveRemoved();
        SyncedFile.Write(_filePath, JsonSerializer.Serialize(projects, WriteOptions), mayReplace: () => !HasNews, saved: mark => _seen = mark);
    }

    // Counts what was changed here since the last time. True if anything was.
    private bool Count(IList<Project> projects)
    {
        var any = false;
        foreach (var project in projects)
        {
            var print = ProjectNews.Print(project);
            if (!_known.TryGetValue(project.Id, out var known)) _known[project.Id] = known = new ProjectNews.Known(project);
            else if (known.Print == print) continue;

            project.Edits = Edits.Add(project.Edits, _here);
            known.Print = print;
            known.Edits = project.Edits;
            known.See(project);
            any = true;
        }
        foreach (var id in _known.Keys.Except(projects.Select(p => p.Id)).ToList())
        {
            _removed[id] = new Removed(id, _known[id].Edits, DateTime.Now);
            _known.Remove(id);
            any = _removedUnsaved = true;
        }
        return any;
    }

    // Puts what's in the file into the list. True if the file has to be written again: something from here isn't in it.
    private bool TakeIn(IList<Project> projects, List<Project> changed)
    {
        var mark = SyncedFile.MarkOf(_filePath);
        if (_taking || mark == null || mark == _seen || Hold?.Invoke() == true || SyncedFile.Read(_filePath) is not { } json) return false; // next time
        List<Project>? there = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(json)) there = JsonSerializer.Deserialize<List<Project>>(json);
        }
        catch (JsonException)
        {
            SyncedFile.KeepDamaged(_filePath);
        }
        if (there == null) // damaged or emptied: what's here goes back in
        {
            _seen = mark;
            return true;
        }

        _taking = true;
        try
        {
            BeforeTaking?.Invoke();
            var save = Count(projects) | PutTogether(projects, there, changed) | Missing(projects, there, changed);
            _seen = mark;
            return save;
        }
        catch (Exception e) // something odd in the file: what's here goes back in, and it's kept beside it
        {
            ErrorLog.Write("Couldn't put in the videos another computer saved: " + e);
            SyncedFile.KeepDamaged(_filePath);
            _seen = mark;
            return true;
        }
        finally
        {
            _taking = false;
        }
    }

    // The videos that aren't in the file: deleted elsewhere, or not there yet. True if any has to be put in it.
    private bool Missing(IList<Project> projects, List<Project> there, List<Project> changed)
    {
        var save = false;
        var missingThere = projects.Where(p => there.All(o => o.Id != p.Id)).ToList();
        var deleted = missingThere.Count > 0 ? LoadRemoved() : new List<Removed>();
        foreach (var mine in missingThere)
        {
            var gone = deleted.LastOrDefault(r => r.Id == mine.Id);
            if (gone == null || !Edits.Knows(gone.Edits, mine.Edits))
            {
                save = true; // new here, or changed here since it was deleted there
            }
            else if (InUse?.Invoke(mine) != true)
            {
                projects.Remove(mine);
                _known.Remove(mine.Id);
                changed.Add(mine);
            }
        }
        return save;
    }

    // `there` is what was saved elsewhere. True if it's missing something from here.
    private bool PutTogether(IList<Project> projects, List<Project> there, List<Project> changed)
    {
        var save = false;
        var at = 0;
        foreach (var other in there)
        {
            if (projects.FirstOrDefault(p => p.Id == other.Id) is not { } mine)
            {
                if (_removed.TryGetValue(other.Id, out var gone) && (other.Edits == null || Edits.Knows(gone.Edits, other.Edits)))
                {
                    save = true; // deleted here, and nothing has been done to it elsewhere since
                    continue;
                }
                projects.Insert(Math.Min(at++, projects.Count), other);
                _known[other.Id] = new ProjectNews.Known(other);
                _removed.Remove(other.Id);
                changed.Add(other);
                continue;
            }

            at = projects.IndexOf(mine) + 1;
            var known = _known[mine.Id];
            var (different, missing) = ProjectNews.Fold(mine, other, known, Format);
            if (different) changed.Add(mine);
            save |= missing;
            known.See(mine);
            known.Edits = mine.Edits;
            // What an old version added is counted as done here, so it goes on to the others from here.
            if (other.Edits != null || !different) known.Print = ProjectNews.Print(mine);
        }
        return save;
    }

    // Which videos were deleted, with what was known of them then: to another computer, one that's missing from the
    // file could as well be one the file didn't have yet.
    private List<Removed> LoadRemoved()
    {
        try
        {
            return SyncedFile.Read(_removedPath) is { Length: > 0 } json ? JsonSerializer.Deserialize<List<Removed>>(json) ?? new() : new();
        }
        catch (JsonException)
        {
            return new List<Removed>();
        }
    }

    private void SaveRemoved()
    {
        var all = LoadRemoved().Where(r => !_removed.ContainsKey(r.Id) && r.When > DateTime.Now.AddDays(-120)).Concat(_removed.Values).ToList();
        _removedUnsaved = !SyncedFile.Write(_removedPath, JsonSerializer.Serialize(all));
    }
}
