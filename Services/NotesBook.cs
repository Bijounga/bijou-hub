using System.IO;
using System.Windows.Threading;
using BijouHub.Models;

namespace BijouHub.Services;

// A tab: what it opens, what it's called, its channel's color, whether it can be closed, and whether it's here
// because there's a session on it.
public sealed record NoteTab(string Key, string Name, string? Color, bool CanClose, bool InSession);

// Every note there is, behind one door: the notepad ("General"), notes on a topic, each project's own notes, and today's.
// Home and the notes widget both show them through here, so a note open in two places is one note. It's saved a moment
// after typing stops, and never before what's already in the file has been read.
public sealed class NotesBook
{
    public const string All = "all", Today = "today", General = "general";
    private const string TopicPrefix = "topic:", ProjectPrefix = "project:";

    public static bool IsTopic(string key) => key.StartsWith(TopicPrefix, StringComparison.Ordinal);
    public static bool IsProject(string key) => key.StartsWith(ProjectPrefix, StringComparison.Ordinal);
    public static string KeyOf(Project project) => ProjectPrefix + project.Id;
    private static string TopicKey(string name) => TopicPrefix + name;
    private static string TopicOf(string key) => key[TopicPrefix.Length..];

    private sealed class Note
    {
        public string? Text;       // null until it's been read
        public bool Dirty;         // typed since it was saved
        public string? Was;        // a project's: what the project had when that typing began
        public NotesStore? Store;  // null for a project's: those are saved with the project
    }

    private readonly SettingsStoreLink _settings;
    private readonly Func<IEnumerable<Project>> _projects;
    private readonly Action<Project, string, bool> _takeProjectNotes;
    private readonly Func<string> _readToday;
    private readonly Action<string> _writeToday;
    private readonly Dictionary<string, Note> _notes = new();
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<string> _tabs;
    private List<string> _topics;
    private string? _live;
    private string? _liveAfter; // the tab the session's own was put behind ("" for in front); behind General until then
    private string _shown = ""; // the tabs as they were last told about

    // How the book reads and changes the settings.
    public sealed record SettingsStoreLink(Func<AppSettings> Load, Action<Action<AppSettings>> Change);

    // `takeProjectNotes` puts typed text into a project, and saves the projects if it's told to.
    public NotesBook(SettingsStoreLink settings, Func<IEnumerable<Project>> projects, Action<Project, string, bool> takeProjectNotes, Func<string> readToday, Action<string> writeToday)
    {
        (_settings, _projects, _takeProjectNotes, _readToday, _writeToday) = (settings, projects, takeProjectNotes, readToday, writeToday);
        _tabs = settings.Load().NoteTabs.ToList();
        _topics = TopicNotes.Names() ?? _tabs.Where(IsTopic).Select(TopicOf).ToList();
        _save.Tick += (_, _) => Flush();
        _wait.Tick += (_, _) => ReadWaiting();
        _shown = Print();
    }

    public event Action<string>? Changed;          // a note's text, by its key
    public event Action? TabsChanged;
    public event Action<string, string>? Renamed; // its key before, and now
    public event Action<string?, string?>? InSession; // the project before, and now
    public event Action? StatusChanged;
    public string Status { get; private set; } = "";
    public string Trouble => Status is "…" or "saved" ? "" : Status; // only what's worth saying where nobody asked

    // ---------- What there is ----------

    // The tabs in their row. Today's notes are only on Home.
    public List<NoteTab> Tabs(bool home)
    {
        var tabs = new List<NoteTab> { new(All, "All", null, false, false) };
        if (home) tabs.Add(new(Today, "Today", null, false, false));
        tabs.AddRange(Row().Select(Describe).OfType<NoteTab>());
        return tabs;
    }

    // The ones that can be sorted, in their order. General is first until it's been put somewhere.
    private List<string> Row()
    {
        List<string> row = _tabs.Contains(General) ? [.. _tabs] : [General, .. _tabs];
        if (_live == null || row.Contains(_live)) return row;
        var after = _liveAfter == null ? -1 : row.IndexOf(_liveAfter);
        row.Insert(_liveAfter == "" ? 0 : (after >= 0 ? after : row.IndexOf(General)) + 1, _live);
        return row;
    }

    public static bool CanSort(string key) => key is not (All or Today);

    // The row as it was just put. Tabs there was no room to show go behind the ones that were.
    public void Sort(IReadOnlyList<string> shown)
    {
        var row = Row();
        var now = shown.Where(row.Contains).Concat(row.Except(shown)).ToList();
        if (now.SequenceEqual(row)) return;
        if (_live != null && !_tabs.Contains(_live))
        {
            var at = now.IndexOf(_live);
            _liveAfter = at == 0 ? "" : now[at - 1];
            now.RemoveAt(at);
        }
        _tabs.Clear();
        _tabs.AddRange(now);
        KeepTabs();
    }

    // Everything with something in it, for seeing all of it at once: what's in the row first.
    public List<NoteTab> Everything(bool home) => Tabs(home).Skip(1)
        .Concat(_topics.Select(t => Describe(TopicKey(t))).OfType<NoteTab>())
        .Concat(_projects().Where(p => !string.IsNullOrWhiteSpace(p.NotesPlainText)).Select(p => Describe(KeyOf(p))).OfType<NoteTab>())
        .DistinctBy(t => t.Key).ToList();

    // What can be added as a tab, or gone to: topics, then projects in the sidebar's order.
    public List<(NoteTab Tab, bool Open)> Choices() => _topics.Select(TopicKey).Concat(_projects().Select(KeyOf))
        .Select(Describe).OfType<NoteTab>().Select(t => (t, _tabs.Contains(t.Key) || t.Key == _live)).ToList();

    // Null when it isn't there (any more).
    public NoteTab? Describe(string key)
    {
        if (key == All) return new(All, "All", null, false, false);
        if (key == Today) return new(Today, "Today", null, false, false);
        if (key == General) return new(General, "General", null, false, false);
        if (IsTopic(key)) return _topics.Contains(TopicOf(key)) ? new(key, TopicOf(key), null, true, false) : null;
        return ProjectOf(key) is { } project ? new(key, project.Name, project.ChannelColor, key != _live || _tabs.Contains(key), key == _live) : null;
    }

    public Project? ProjectOf(string key) => IsProject(key) ? _projects().FirstOrDefault(p => KeyOf(p) == key) : null;

    // ---------- Tabs ----------

    public void Open(string key)
    {
        if (!(IsTopic(key) || IsProject(key)) || _tabs.Contains(key)) return;
        _tabs.Add(key);
        KeepTabs();
    }

    // Only the tab goes. Its notes stay where they are.
    public void Close(string key)
    {
        if (_tabs.Remove(key)) KeepTabs();
    }

    private void KeepTabs()
    {
        _settings.Change(s => s.NoteTabs = _tabs.ToList());
        TellTabs();
    }

    private string Print() => string.Join('\n', Tabs(true).Select(t => $"{t.Key}|{t.Name}|{t.Color}|{t.InSession}"));

    private void TellTabs()
    {
        var now = Print();
        if (now == _shown) return;
        _shown = now;
        TabsChanged?.Invoke();
    }

    // There's a session on this project now (null: on none). Its tab is there for as long as that lasts.
    public void SetSession(Project? project)
    {
        var now = project == null ? null : KeyOf(project);
        if (now == _live) return;
        var before = _live;
        _live = now;
        TellTabs();
        InSession?.Invoke(before, now);
    }

    // ---------- Topics ----------

    // A new note on a topic, in the row. Null when it can't be made right now; one that's there already is opened.
    public string? NewTopic(string? typed)
    {
        var name = TopicNotes.Clean(typed);
        if (name != null && _topics.FirstOrDefault(t => t.Equals(name, StringComparison.CurrentCultureIgnoreCase)) is { } there)
        {
            Open(TopicKey(there));
            return TopicKey(there);
        }
        return MakeTopic(name ?? TopicNotes.Free("Note", _topics), "");
    }

    private string? MakeTopic(string name, string text)
    {
        try
        {
            RefreshTopics(); // one with this name may have come in from the other computer
            name = TopicNotes.Free(name, _topics);
            var store = TopicNotes.Create(name, text);
            _topics = _topics.Append(name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            _notes[TopicKey(name)] = new Note { Text = text, Store = store };
            Open(TopicKey(name));
            return TopicKey(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("the folder is away, try again");
            return null;
        }
    }

    // Its new key, or the one it has when it can't be called that.
    public string RenameTopic(string key, string typed)
    {
        var (old, name) = (TopicOf(key), TopicNotes.Clean(typed));
        if (name == null || name == old || NoteOf(key) is not { Store: { } store }) return key;
        name = TopicNotes.Free(name, _topics.Where(t => t != old));
        Flush();
        try { store.MoveTo(TopicNotes.PathOf(name)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("can't be renamed right now");
            return key;
        }
        _topics = _topics.Where(t => t != old).Append(name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        _notes[TopicKey(name)] = _notes[key];
        _notes.Remove(key);
        if (_tabs.IndexOf(key) is >= 0 and var at) _tabs[at] = TopicKey(name);
        Renamed?.Invoke(key, TopicKey(name)); // before the tabs are told: whoever's on it stays on it
        KeepTabs();
        return TopicKey(name);
    }

    // The note and what's in it. Gives back the way to have it again, or null if it couldn't be done.
    public Action? DeleteTopic(string key)
    {
        if (Read(key) is not { } text) return null;
        var (name, at) = (TopicOf(key), _tabs.IndexOf(key));
        NoteBackups.Keep(name, "topic", text);
        try { File.Delete(TopicNotes.PathOf(name)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("can't be deleted right now");
            return null;
        }
        _notes.Remove(key);
        _topics = _topics.Where(t => t != name).ToList();
        _tabs.Remove(key);
        KeepTabs();
        return () =>
        {
            if (MakeTopic(name, text) is not { } again || at < 0 || at >= _tabs.Count) return;
            _tabs.Remove(again);
            _tabs.Insert(at, again);
            KeepTabs();
        };
    }

    // ---------- Reading ----------

    // Null while it can't be read: then nothing may be typed over it (see Changed for when it's in).
    public string? Read(string key)
    {
        if (key == Today) return _readToday();
        return NoteOf(key)?.Text;
    }

    private Note? NoteOf(string key)
    {
        if (key == All || key == Today) return null;
        if (_notes.TryGetValue(key, out var note))
        {
            if (note.Text == null) Load(key, note);
            return note;
        }
        if (IsProject(key))
        {
            if (ProjectOf(key) is not { } project) return null;
            return _notes[key] = new Note { Text = project.NotesPlainText ?? "" };
        }
        if (key != General && !_topics.Contains(TopicOf(key))) return null;
        note = _notes[key] = new Note { Store = new NotesStore(key == General ? null : TopicNotes.PathOf(TopicOf(key))) };
        Load(key, note);
        return note;
    }

    // False when the file can't be read right now; what's there stays, and it's looked at again soon.
    private bool Load(string key, Note note)
    {
        if (note.Store!.Load() is not { } text)
        {
            if (note.Text == null)
            {
                Say("waiting for the folder");
                _wait.Start();
            }
            return false;
        }
        // Typed when it couldn't be saved any more: both are there now.
        if (note.Text == null && note.Store.TakeUnsaved(text) is { } both)
        {
            note.Text = both;
            note.Dirty = true;
            _save.Start();
            return true;
        }
        note.Text = text;
        return true;
    }

    private void ReadWaiting()
    {
        _wait.Stop();
        foreach (var (key, note) in _notes.Where(n => n.Value.Text == null).ToList())
            if (Load(key, note)) Changed?.Invoke(key);
        if (_notes.Values.All(n => n.Text != null) && Status == "waiting for the folder") Say("");
    }

    // The files changed under the notes (a phone edit, the other computer): show it. With something typed here that
    // isn't saved yet, saving that puts the two together.
    public void Reload()
    {
        RefreshTopics();
        foreach (var (key, note) in _notes.Where(n => n.Value is { Store: not null, Dirty: false, Text: not null }).ToList())
        {
            if (!note.Store!.HasNews) continue;
            var before = note.Text;
            if (Load(key, note) && !NoteText.Same(before, note.Text)) Changed?.Invoke(key);
        }
    }

    private void RefreshTopics()
    {
        if (TopicNotes.Names() is not { } names) return;
        // One that's gone but was typed in since is saved again, so it's still here.
        foreach (var name in _topics.Where(t => !names.Contains(t) && _notes.TryGetValue(TopicKey(t), out var note) && note.Dirty)) names.Add(name);
        if (names.SequenceEqual(_topics)) return;
        foreach (var gone in _topics.Except(names)) _notes.Remove(TopicKey(gone));
        _topics = names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        TellTabs();
    }

    // Projects were added, renamed or deleted, or their notes changed somewhere else in BijouHub.
    public void ProjectsChanged()
    {
        foreach (var (key, note) in _notes.Where(n => IsProject(n.Key)).ToList())
        {
            if (ProjectOf(key) is not { } project) { _notes.Remove(key); continue; }
            if (note.Dirty || NoteText.Same(note.Text, project.NotesPlainText)) continue;
            note.Text = project.NotesPlainText ?? "";
            Changed?.Invoke(key);
        }
        TellTabs();
    }

    public void TodayChanged() => Changed?.Invoke(Today);

    // ---------- Writing ----------

    public void Write(string key, string text)
    {
        if (key == Today)
        {
            if (_readToday() != text) _writeToday(text); // which comes back as TodayChanged
            return;
        }
        if (NoteOf(key) is not { Text: not null } note || note.Text == text) return;
        if (!note.Dirty) note.Was = note.Text;
        note.Text = text;
        note.Dirty = true;
        Say("…");
        _save.Stop();
        _save.Start();
        Changed?.Invoke(key);
    }

    // Whatever's typed goes to where it's kept, now.
    public void Flush() => Flush(saveProjects: true);

    // `saveProjects` false: into the projects only, for when they're about to be saved anyway.
    public void Flush(bool saveProjects)
    {
        _save.Stop();
        var (did, waits) = (false, false);
        foreach (var (key, note) in _notes.Where(n => n.Value.Dirty).ToList())
        {
            did = true;
            if (note.Store == null)
            {
                note.Dirty = false;
                if (ProjectOf(key) is not { } project) continue;
                // Something else in BijouHub wrote in them meanwhile: that's kept as well.
                if (!NoteText.Same(project.NotesPlainText, note.Was))
                    note.Text = NoteText.Join(note.Text!, project.NotesPlainText, NoteText.Keys(note.Was).ToHashSet(), new HashSet<string>());
                _takeProjectNotes(project, note.Text!, saveProjects);
                Changed?.Invoke(key);
                continue;
            }
            // This PC's own disk is always there.
            NoteBackups.Keep(key == General ? "General" : TopicOf(key), key == General ? "notepad" : "topic", note.Text);
            try
            {
                var saved = note.Store.Save(note.Text!);
                note.Dirty = false;
                note.Store.DropUnsaved();
                if (saved == note.Text) continue;
                note.Text = saved;
                Changed?.Invoke(key);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                waits = true; // the sync folder is busy: again in a moment
            }
        }
        if (waits) _save.Start();
        if (did) Say(waits ? "not saved yet" : "saved");
    }

    // On the way out: what still can't be saved waits on this computer.
    public void Leave()
    {
        Flush(saveProjects: false);
        _save.Stop();
        _wait.Stop();
        foreach (var note in _notes.Values.Where(n => n is { Dirty: true, Store: not null })) note.Store!.KeepUnsaved(note.Text!);
    }

    private void Say(string status)
    {
        if (Status == status) return;
        Status = status;
        StatusChanged?.Invoke();
    }
}
