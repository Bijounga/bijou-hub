// Notes with tabs: topics as files, moving lines, what's kept when the folder's away, and bringing them all along.
using BijouHub.Models;
using BijouHub.Services;

static class Notes
{
    static Action<bool, string> _check = null!;
    static void Check(bool ok, string what) => _check(ok, "notes: " + what);
    static void Same(string? got, string? wanted, string what) => Check(got == wanted, what + (got == wanted ? "" : $"\n          got    {got}\n          wanted {wanted}"));

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        // A sync folder of its own, as on the two computers.
        var (settings, before) = (new AppSettingsStore(), new AppSettingsStore().Load().DataFolderPath);
        void Sync(string? folder) { var s = settings.Load(); s.DataFolderPath = folder; settings.Save(s); }
        var cloud = Path.Combine(DataPaths.LocalDir, "notes cloud");
        Directory.CreateDirectory(cloud);
        Sync(cloud);
        Names();
        Moving();
        Topics();
        Away();
        Copies();
        Along();
        Sync(before);
        Directory.Delete(cloud, true);
    }

    static void Names()
    {
        Same(TopicNotes.Clean("  After   Effects "), "After Effects", "a topic's name loses the spaces around it");
        Same(TopicNotes.Clean("AC/DC: riffs?"), "AC DC riffs", "and what a file can't be called");
        Same(TopicNotes.Clean("a\r\nb\tc"), "a b c", "and line breaks");
        Same(TopicNotes.Clean("notes..."), "notes", "and dots at the end, which Windows drops");
        Same(TopicNotes.Clean("con"), "con note", "a name Windows keeps for itself gets a word more");
        Same(TopicNotes.Clean("NUL.txt"), "NUL.txt note", "with an ending, too");
        Same(TopicNotes.Clean("..\\..\\projects"), "projects", "it can't lead out of the folder");
        Check(TopicNotes.Clean("  /:* ") == null && TopicNotes.Clean(null) == null && TopicNotes.Clean("...") == null, "nothing left is no name");
        Check(TopicNotes.Clean(new string('x', 90))!.Length == TopicNotes.LongestName, "a long one is cut");
        Same(TopicNotes.Clean("Résumé 🎬"), "Résumé 🎬", "letters from anywhere stay");
        Same(TopicNotes.Free("Note", ["note", "Note 2"]), "Note 3", "one that's taken gets a number, whatever its capitals");
        Same(TopicNotes.Free("Note", []), "Note", "and one that isn't stays");
    }

    static void Moving()
    {
        // The selection is between the two ^; lines are shown with |.
        void Take(string shown, string left, string taken, string what)
        {
            var text = shown.Replace("|", "\r\n");
            var (from, to) = (text.IndexOf('^'), text.LastIndexOf('^') - 1);
            text = text.Replace("^", "");
            var got = NoteText.TakeLines(text, from, to - from);
            Same($"{got.Left}  <<  {got.Taken}".Replace("\r\n", "|"), $"{left}  <<  {taken}", what);
        }
        Take("a|b^x^b|c", "a|c", "bxb", "part of a line selected moves all of it");
        Take("a|^b|c|^d", "a|d", "b|c", "whole lines, up to the start of the next one");
        Take("^a|b^", "", "a|b", "all of it leaves nothing");
        Take("^a^|b", "b", "a", "the first line");
        Take("a|^b^", "a", "b", "the last line leaves no empty one behind");
        Take("a||^b^||c", "a||c", "b", "a gap on both sides stays one gap");
        Take("a|^b^||c", "a||c", "b", "a gap after it stays");
        Take("a||^b^|c", "a||c", "b", "and one before it");
        Take("a|b^|^c", "a|c", "b", "the end of a line up to the next line's start is just that line");

        Same(NoteText.AddLines("a\r\nb\r\n\r\n", "c"), "a\r\nb\r\nc", "moved lines go right under the last one");
        Same(NoteText.AddLines("", "c"), "c", "or are the first");
        Same(NoteText.AddLines(null, "c"), "c", "in a project without notes, too");
        Same(NoteText.AddLines("a\nb", "c"), "a\nb\nc", "with the line ends that note has");

        // Nothing goes missing, whatever is selected.
        var random = new Random(4);
        var lost = 0;
        for (var i = 0; i < 4000; i++)
        {
            var text = string.Join(random.Next(2) == 0 ? "\r\n" : "\n", Enumerable.Range(0, random.Next(1, 8)).Select(n => random.Next(4) == 0 ? "" : $"{(char)('a' + n)}{random.Next(9)}"));
            var start = random.Next(text.Length + 1);
            var (left, taken) = NoteText.TakeLines(text, start, random.Next(text.Length - start + 1));
            var now = NoteText.Lines(left).Concat(NoteText.Lines(taken)).Where(l => l.Trim().Length > 0).Order();
            if (!now.SequenceEqual(NoteText.Lines(text).Where(l => l.Trim().Length > 0).Order())) lost++;
        }
        Check(lost == 0, $"4000 random selections: every line is in one of the two ({lost} weren't)");
    }

    static void Topics()
    {
        Check(TopicNotes.Names() is { Count: 0 }, "no topics to begin with");
        TopicNotes.Create("Premiere", "ripple edit: B");
        TopicNotes.Create("notes", "about the word notes");
        Same(string.Join(",", TopicNotes.Names()!), "notes,Premiere", "two made, in the order of the alphabet");
        var (here, there) = (new NotesStore(TopicNotes.PathOf("Premiere")), new NotesStore(TopicNotes.PathOf("Premiere")));
        here.Load(); there.Load();
        here.Save("ripple edit: B\r\nfrom here");
        Check(there.HasNews, "the other computer notices");
        Same(there.Save("ripple edit: B\r\nfrom there").Replace("\r", ""), "ripple edit: B\nfrom here\nfrom there", "written on both: both lines stay");

        here.Load();
        here.MoveTo(TopicNotes.PathOf("Premiere Pro"));
        here.Save(here.Load() + "\r\nand on");
        Same(string.Join(",", TopicNotes.Names()!), "notes,Premiere Pro", "renamed, it's one note, and saving goes on in it");
        here.MoveTo(TopicNotes.PathOf("premiere pro"));
        Same(string.Join(",", TopicNotes.Names()!), "notes,premiere pro", "only the capitals changed");
        try { here.MoveTo(TopicNotes.PathOf("notes")); Check(false, "a rename never goes over another note"); }
        catch (IOException) { Same(new NotesStore(TopicNotes.PathOf("notes")).Load(), "about the word notes", "a rename never goes over another note"); }
    }

    static void Away()
    {
        var sync = DataPaths.SyncDir;
        var topic = new NotesStore(TopicNotes.PathOf("notes"));
        var pad = new NotesStore();
        File.WriteAllText(NotesStore.NotepadPath, "milk");
        topic.Load(); pad.Load();
        topic.KeepUnsaved("about the word notes\r\ntyped while it was away");
        pad.KeepUnsaved("milk\r\nbread");
        Same(new NotesStore().TakeUnsaved("milk\neggs")!.Replace("\r", ""), "milk\neggs\nbread", "the notepad gets what waited, and keeps what came in");
        Same(new NotesStore(TopicNotes.PathOf("notes")).TakeUnsaved("about the word notes")!.Replace("\r", ""), "about the word notes\ntyped while it was away", "a topic called notes isn't mixed up with it");
        pad.DropUnsaved(); topic.DropUnsaved();
        Check(new NotesStore().TakeUnsaved("x") == null && Directory.GetFiles(DataPaths.LocalDir, "unsaved-note*").Length == 0, "once it's in, it doesn't wait any more");

        Directory.Move(sync, sync + "-away");
        try
        {
            Check(TopicNotes.Names() == null, "with the folder away, the topics aren't known, which isn't none");
            Check(new NotesStore(TopicNotes.PathOf("notes")).Load() == null && new NotesStore().Load() == null, "and a note can't be read, which isn't empty");
            try { TopicNotes.Create("too soon"); Check(false, "nothing's made in its place"); }
            catch (IOException) { Check(!Directory.Exists(sync), "nothing's made in its place"); }
        }
        finally { if (!Directory.Exists(sync)) Directory.Move(sync + "-away", sync); }
    }

    static void Copies()
    {
        var folder = Path.Combine(DataPaths.LocalDir, "note-backups");
        string[] Of(string name) => Directory.Exists(folder) ? Directory.GetFiles(folder, $"* {name}*.txt") : [];
        NoteBackups.Keep("General", "notepad", "one\ntwo");
        NoteBackups.Keep("AC/DC", "topic", "riff");
        Check(Of("General notepad").Length == 1 && Of("AC_DC topic").Length == 1, "the notepad and topics have a copy of the day on this computer");
        var evening = string.Join("\n", Enumerable.Range(0, 40).Select(n => $"something important, number {n}"));
        NoteBackups.Keep("General", "notepad", evening);
        NoteBackups.Keep("General", "notepad", "oops");
        Check(Of("General notepad").Any(f => File.ReadAllText(f) == evening), "an evening's notes typed over are still there");
        NoteBackups.Keep("General", "notepad", "");
        Check(Of("General notepad").Any(f => File.ReadAllText(f) == "oops"), "emptying a note doesn't empty its copy");
        NoteBackups.Keep(new Project { Name = "Video", NotesPlainText = "script" });
        Check(Of("Video").Length == 1, "a project's, as before");
    }

    static void Along()
    {
        var to = Path.Combine(DataPaths.LocalDir, "new sync folder");
        Directory.CreateDirectory(Path.Combine(to, TopicNotes.FolderName));
        File.WriteAllText(Path.Combine(to, TopicNotes.FolderName, "notes.txt"), "was there first");
        DataPaths.BringAlong(to);
        Same(File.ReadAllText(Path.Combine(to, "notes.txt")), "milk", "a new sync folder gets the notepad");
        Check(File.ReadAllText(Path.Combine(to, TopicNotes.FolderName, "premiere pro.txt")).EndsWith("and on"), "and every topic");
        Same(File.ReadAllText(Path.Combine(to, TopicNotes.FolderName, "notes.txt")), "was there first", "and what's in it already stays");
        Directory.Delete(to, true);
    }
}
