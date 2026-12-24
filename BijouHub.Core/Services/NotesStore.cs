using System.IO;

namespace BijouHub.Services;

// The notes widget's text: one plain file in the sync folder, so what you jotted on one computer (or
// the phone) is there on the other.
public class NotesStore
{
    private readonly string _file = Path.Combine(DataPaths.SyncDir, "notes.txt");
    private readonly HashSet<string> _had = new(); // every line there has been here (see NoteText.Join)
    private readonly HashSet<string> _added = new();
    private SyncedFile.Mark? _seen;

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

    private void See(string text, SyncedFile.Mark? mark)
    {
        _had.UnionWith(NoteText.Keys(text));
        _seen = mark;
    }
}
