using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BijouHub.Models;

namespace BijouHub.Services;

// Puts a video together with the same video as another computer saved it (see Edits). The video here is changed in
// place, steps included, since the screen and a running session hold on to them.
public static class ProjectNews
{
    // Notes that are kept formatted (Windows), with their words changed from `was` to `now`. Null if that can't be done.
    public delegate string? Format(string rich, string? was, string now);

    // What's remembered here about a video, to tell what was changed here from what was changed elsewhere.
    public sealed class Known
    {
        public string Print = "";   // as last saved or taken in: different by now means it was changed here
        public Project Start;       // as it last came out of the file
        public string? FromOld;     // the notes last taken from a version that doesn't count
        public Dictionary<string, int>? Edits; // the counts it has now
        public string? Settled;     // what was last put in the file to settle a difference

        // Every line and step it has had here: one that's gone was taken out here.
        public readonly HashSet<string> Lines = new();
        public readonly HashSet<string> Steps = new();
        public readonly HashSet<string> Added = new(); // see NoteText.Join

        public Known(Project project)
        {
            Print = ProjectNews.Print(project);
            Start = project.Clone();
            Edits = project.Edits;
            See(project);
        }

        public void See(Project project)
        {
            Lines.UnionWith(NoteText.Keys(project.NotesPlainText));
            See(project.Goals);
        }

        private void See(IEnumerable<Goal> steps)
        {
            foreach (var step in steps)
            {
                Steps.Add(step.Id);
                See(step.SubGoals);
            }
        }
    }

    // Changed: the video here is different now. Save: the file is missing something from here.
    public static (bool Changed, bool Save) Fold(Project here, Project there, Known known, Format? format = null)
    {
        var (before, other) = (Print(here), Print(there));
        if (before == other)
        {
            here.Edits = Edits.Join(here.Edits, there.Edits);
            return (false, false);
        }

        var settling = Edits.Compare(here.Edits, there.Edits) == Edits.Copy.Same;
        if (there.Edits == null)
        {
            AddFromOldVersion(here, there, known, format);
        }
        else
        {
            switch (Edits.Compare(here.Edits, there.Edits))
            {
                case Edits.Copy.Older:
                    return (false, true);
                case Edits.Copy.Newer:
                    TakeAll(here, there, format);
                    break;
                case Edits.Copy.Both:
                    Combine(here, there, known, format);
                    break;
                case Edits.Copy.Same:
                    Settle(here, there, before, other, format);
                    break;
            }
            here.Edits = Edits.Join(here.Edits, there.Edits);
            known.Start = here.Clone();
        }
        var after = Print(here);
        var save = after != other;
        if (save && there.Edits != null && settling)
        {
            save = known.Settled != after; // once, or two computers would go on correcting each other
            known.Settled = after;
        }
        return (after != before, save);
    }

    private static void TakeAll(Project here, Project there, Format? format)
    {
        here.Name = there.Name;
        here.LinkedModeId = there.LinkedModeId;
        here.ChannelId = there.ChannelId;
        here.IsMain = there.IsMain;
        here.DefaultTargetMinutes = there.DefaultTargetMinutes;
        here.DueDate = there.DueDate;
        here.Notes = there.Notes.ToList();
        TakeSteps(here.Goals, there.Goals);
        SetNotes(here, there.NotesPlainText, there.FreeformNotesXaml, format);
    }

    private static void TakeSteps(ObservableCollection<Goal> here, IEnumerable<Goal> there)
    {
        var steps = there.Select(step =>
        {
            if (here.FirstOrDefault(s => s.Id == step.Id) is not { } mine) return step.Clone();
            mine.Name = step.Name;
            mine.Weight = step.Weight;
            mine.IsComplete = step.IsComplete;
            TakeSteps(mine.SubGoals, step.SubGoals);
            return mine;
        }).ToList();
        if (here.SequenceEqual(steps)) return;
        here.Clear();
        foreach (var step in steps) here.Add(step);
    }

    // Changed in both places since they were last the same.
    private static void Combine(Project here, Project there, Known known, Format? format)
    {
        var start = known.Start;
        var shared = Edits.Knows(there.Edits, start.Edits); // the other copy was made from `start` as well

        T Pick<T>(Func<Project, T> of)
        {
            var (mine, theirs) = (of(here), of(there));
            return shared ? Equals(mine, of(start)) ? theirs : mine : mine is null ? theirs : mine;
        }
        here.Name = Pick(p => p.Name);
        here.LinkedModeId = Pick(p => p.LinkedModeId);
        here.ChannelId = Pick(p => p.ChannelId);
        here.IsMain = Pick(p => p.IsMain);
        here.DefaultTargetMinutes = Pick(p => p.DefaultTargetMinutes);
        here.DueDate = Pick(p => p.DueDate);
        AddSessionNotes(here, there);
        CombineSteps(here.Goals, there.Goals, start.Goals, shared, known.Steps);

        if (shared && NoteText.Same(here.NotesPlainText, start.NotesPlainText))
            SetNotes(here, there.NotesPlainText, there.FreeformNotesXaml, format);
        else if (!NoteText.Same(there.NotesPlainText, start.NotesPlainText))
            SetNotes(here, NoteText.Join(here.NotesPlainText, there.NotesPlainText, known.Lines, known.Added), null, format);
    }

    private static void CombineSteps(ObservableCollection<Goal> here, IList<Goal> there, IList<Goal> start, bool shared, HashSet<string> had)
    {
        foreach (var step in there)
        {
            var was = shared ? start.FirstOrDefault(s => s.Id == step.Id) : null;
            if (here.FirstOrDefault(s => s.Id == step.Id) is not { } mine)
            {
                if (!had.Contains(step.Id)) here.Add(step.Clone());
                continue;
            }
            if (was == null)
            {
                mine.IsComplete |= step.IsComplete;
            }
            else
            {
                if (mine.IsComplete == was.IsComplete) mine.IsComplete = step.IsComplete;
                if (mine.Name == was.Name) mine.Name = step.Name;
                if (mine.Weight == was.Weight) mine.Weight = step.Weight;
            }
            CombineSteps(mine.SubGoals, step.SubGoals, was?.SubGoals ?? [], shared, had);
        }
        if (!shared) return;
        foreach (var gone in here.Where(s => there.All(t => t.Id != s.Id) && start.Any(w => w.Id == s.Id && Print(w) == Print(s))).ToList())
            here.Remove(gone);
    }

    // Two computers put the same changes together at the same moment, and it came out a little different. Both take
    // the same one, so they don't go on correcting each other; no line of either is left out.
    private static void Settle(Project here, Project there, string mine, string theirs, Format? format)
    {
        var (a, b) = (here.NotesPlainText, there.NotesPlainText);
        var rich = here.FreeformNotesXaml;
        var takeTheirs = string.IsNullOrEmpty(rich) != string.IsNullOrEmpty(there.FreeformNotesXaml)
            ? string.IsNullOrEmpty(rich)
            : string.CompareOrdinal(theirs, mine) > 0;
        if (takeTheirs) TakeAll(here, there, format);
        var (kept, other) = takeTheirs ? (b, a) : (a, b);
        var all = NoteText.Join(kept, other, new HashSet<string>(), new HashSet<string>());
        if (!NoteText.Same(all, kept)) SetNotes(here, all, null, format);
    }

    // Saved by a version that doesn't count changes, so its copy may be old: what's new in it is added, and nothing
    // that's here is changed or taken out.
    private static void AddFromOldVersion(Project here, Project there, Known known, Format? format)
    {
        AddSessionNotes(here, there);
        AddSteps(here.Goals, there.Goals, known.Start.Goals, known.Steps);

        if (NoteText.FromOldVersion(here.NotesPlainText, there.NotesPlainText, known.Lines, known.Added, ref known.FromOld) is not { } notes) return;
        SetNotes(here, notes, NoteText.Same(notes, there.NotesPlainText) ? there.FreeformNotesXaml : null, format);
    }

    private static void AddSteps(ObservableCollection<Goal> here, IEnumerable<Goal> there, IList<Goal> start, HashSet<string> had)
    {
        foreach (var step in there)
        {
            var was = start.FirstOrDefault(s => s.Id == step.Id);
            if (here.FirstOrDefault(s => s.Id == step.Id) is { } mine)
            {
                if (step.IsComplete && was?.IsComplete != true) mine.IsComplete = true;
                AddSteps(mine.SubGoals, step.SubGoals, was?.SubGoals ?? [], had);
            }
            else if (!had.Contains(step.Id))
            {
                here.Add(step.Clone());
            }
        }
    }

    private static void AddSessionNotes(Project here, Project there)
    {
        var known = here.Notes.Select(n => (n.Timestamp.ToUniversalTime(), n.Text)).ToHashSet();
        var missing = there.Notes.Where(n => known.Add((n.Timestamp.ToUniversalTime(), n.Text))).ToList();
        if (missing.Count > 0) here.Notes = here.Notes.Concat(missing).OrderBy(n => n.Timestamp).ToList();
    }

    private static void SetNotes(Project here, string? text, string? rich, Format? format)
    {
        if (string.IsNullOrEmpty(rich))
        {
            if (NoteText.Same(here.NotesPlainText, text)) return; // the same words: the formatting here still fits them
            rich = here.FreeformNotesXaml is { Length: > 0 } formatted && !string.IsNullOrWhiteSpace(text) ? format?.Invoke(formatted, here.NotesPlainText, text) : null;
        }
        here.NotesPlainText = text;
        here.FreeformNotesXaml = rich;
    }

    // Everything about a video that counts as a change to it, as one text to compare.
    public static string Print(Project project)
    {
        var print = new StringBuilder();
        Put(print, project.Name, project.LinkedModeId, project.ChannelId, project.IsMain, project.DefaultTargetMinutes, project.DueDate,
            string.Join('\n', NoteText.Lines(project.NotesPlainText)), RichPrint(project.FreeformNotesXaml));
        foreach (var note in project.Notes) Put(print, note.Timestamp.ToUniversalTime().Ticks, note.Text);
        foreach (var step in project.Goals) print.Append(Print(step));
        return print.ToString();
    }

    private static string Print(Goal step)
    {
        var print = new StringBuilder("\u001D");
        Put(print, step.Id, step.Name, step.Weight, step.IsComplete);
        foreach (var sub in step.SubGoals) print.Append(Print(sub));
        return print.Append('\u001E').ToString();
    }

    private static void Put(StringBuilder print, params object?[] values)
    {
        foreach (var value in values) print.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\u001F');
    }

    private static readonly ConditionalWeakTable<string, string> RichPrints = new();

    // Formatted notes with the parts that differ from one save to the next left out: the package's own dates and
    // names, and the text color, which is only the theme's.
    public static string RichPrint(string? rich) => string.IsNullOrEmpty(rich) ? "" : RichPrints.GetValue(rich, MakeRichPrint);

    private static string MakeRichPrint(string rich)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using var package = new ZipArchive(new MemoryStream(Convert.FromBase64String(rich)));
            foreach (var part in package.Entries.Where(e => e.FullName.StartsWith("Xaml/", StringComparison.Ordinal) && !e.FullName.Contains("_rels"))
                         .OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                using var bytes = new MemoryStream();
                using (var stream = part.Open()) stream.CopyTo(bytes);
                hash.AppendData(Encoding.UTF8.GetBytes(part.FullName));
                hash.AppendData(part.FullName.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                    ? Encoding.UTF8.GetBytes(ThemeColor.Replace(Encoding.UTF8.GetString(bytes.ToArray()), ""))
                    : bytes.ToArray());
            }
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or IOException)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(rich)); // the older format, which isn't a package
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static readonly Regex ThemeColor = new(@"\sForeground=""[^""]*""|<(\w+)\.Foreground>.*?</\1\.Foreground>", RegexOptions.Singleline | RegexOptions.Compiled);
}
