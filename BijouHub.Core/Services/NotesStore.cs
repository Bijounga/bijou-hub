using System.IO;

namespace BijouHub.Services;

// One note's text: a plain file in the sync folder, so what you jotted on one computer (or the phone) is there on the
// other. The notepad ("General") is notes.txt; notes on other things are in TopicNotes' folder.
public class NotesStore
{
    public static string NotepadPath => Path.Combine(DataPaths.SyncDir, "notes.txt");

    private readonly HashSet<string> _had = new(); // every line there has been here (see NoteText.Join)
    private readonly HashSet<string> _added = new();
    private string _file;
    private SyncedFile.Mark? _seen;

    public NotesStore(string? file = null) => _file = file ?? NotepadPath;

    // The file was written since it was last read or saved here.
    public bool HasNews => SyncedFile.MarkOf(_file) is { } now && now != _seen;

    // Null when it can't be read right now, which is not the same as empty.
    public string? Load()
    {
        var mark = SyncedFile.MarkOf(_file);
        if (SyncedFile.Read(_file) is not { } text) return null;
        See(text, mark);
        return text;
    }

    // Gives back what was saved: what's in the file that isn't known here yet is kept as well.
    public string Save(string text)
    {
        if (HasNews)
        {
            var there = SyncedFile.Read(_file) ?? throw new IOException("The notes can't be read right now.");
            var both = NoteText.Join(text, there, _had, _added);
            if (!NoteText.Same(both, text)) text = both;
        }
        AtomicFile.WriteAllText(_file, text);
        See(text, SyncedFile.MarkOf(_file));
        return text;
    }

    // The note has another name now.
    public void MoveTo(string file)
    {
        File.Move(_file, file);
        _file = file;
        _seen = SyncedFile.MarkOf(file);
    }

    // ---------- Closed while the folder was away ----------

    // What was typed waits on this computer, and goes in the next time.
    public void KeepUnsaved(string text)
    {
        try { AtomicFile.WriteAllText(UnsavedFile, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write("Couldn't keep a note that wasn't saved: " + e.Message); }
    }

    // What waited, put together with what the file has now; null when nothing did. Every line of both is in it.
    public string? TakeUnsaved(string now)
    {
        try { return File.Exists(UnsavedFile) ? NoteText.Join(File.ReadAllText(UnsavedFile), now, new HashSet<string>(), new HashSet<string>()) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Once it's in the file.
    public void DropUnsaved()
    {
        try { File.Delete(UnsavedFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* putting it in twice changes nothing */ }
    }

    // Named for the folder too: a note can be called "notes".
    private string UnsavedFile => Path.Combine(DataPaths.LocalDir, $"unsaved-note {(_file == NotepadPath ? "" : TopicNotes.FolderName + " ")}{Path.GetFileName(_file)}");

    private void See(string text, SyncedFile.Mark? mark)
    {
        _had.UnionWith(NoteText.Keys(text));
        _seen = mark;
    }
}
