namespace BijouHub.Services;

// Notes as lines, for when two computers have both written in them. Nothing written is ever dropped here: at worst
// a line that was taken out in one place while the notes were changed in the other is there again.
public static class NoteText
{
    public static string[] Lines(string? text) => Clean(text).Split('\n');

    // Line endings and blank lines at the end don't make them different notes.
    public static bool Same(string? a, string? b) => Clean(a) == Clean(b);

    private static string Clean(string? text) => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

    // What makes a line the same line: ticking its box, or a space at the end, doesn't change that.
    public static string Key(string line)
    {
        var key = line.Trim();
        return key.StartsWith("[ ] ", StringComparison.Ordinal) || key.StartsWith("[x] ", StringComparison.Ordinal) ? key[4..].Trim() : key;
    }

    public static IEnumerable<string> Keys(string? text) => Lines(text).Select(Key).Where(k => k.Length > 0);

    // Where the cursor goes when `before` turns into `after` under someone who's typing: the same place in the same line.
    public static int Caret(string before, int caret, string after)
    {
        caret = Math.Clamp(caret, 0, before.Length);
        if (after.StartsWith(before[..caret], StringComparison.Ordinal)) return caret;

        var start = caret == 0 ? 0 : before.LastIndexOf('\n', caret - 1) + 1;
        var end = before.IndexOf('\n', caret) is >= 0 and var at ? at : before.Length;
        var line = before[start..end].TrimEnd('\r');
        var number = before[..start].Count(c => c == '\n');

        var (place, away) = (-1, int.MaxValue); // the closest line that reads the same
        var (position, i) = (0, 0);
        foreach (var other in after.Split('\n'))
        {
            if (other.TrimEnd('\r') == line && Math.Abs(i - number) < away) (place, away) = (position, Math.Abs(i - number));
            position += other.Length + 1;
            i++;
        }
        return place < 0 ? Math.Min(caret, after.Length) : place + Math.Min(caret - start, line.Length);
    }

    // ---------- Moving lines from one note to another ----------

    // The whole lines a selection touches, taken out. What's left closes up, but a gap between two parts stays a gap.
    public static (string Left, string Taken) TakeLines(string text, int start, int length)
    {
        start = Math.Clamp(start, 0, text.Length);
        var end = Math.Clamp(start + Math.Max(0, length), start, text.Length);
        if (end > start && text[end - 1] == '\n') end--; // up to the start of a line isn't that line too
        var from = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        var to = text.IndexOf('\n', end) is >= 0 and var at ? at : text.Length;

        var (before, after) = (text[..from], text[to..]);
        var (above, below) = (before.TrimEnd(), after.TrimStart('\r', '\n'));
        var gap = before.Length > 0 && Lines(before + "|").Reverse().Skip(1).TakeWhile(l => l.Trim().Length == 0).Any() || after.Replace("\r", "").StartsWith("\n\n", StringComparison.Ordinal);
        var line = text.Contains("\r\n") ? "\r\n" : "\n";
        var left = above.Length == 0 ? below : below.Trim().Length == 0 ? above : above + line + (gap ? line : "") + below;
        return (left, text[from..to].Trim('\r', '\n'));
    }

    // They go at the end.
    public static string AddLines(string? text, string lines) =>
        string.IsNullOrWhiteSpace(text) ? lines : text.TrimEnd() + (text.Contains("\r\n") ? "\r\n" : "\n") + lines;

    // Every line of `part` is in `whole` too, in the same order.
    public static bool Covers(string? whole, string? part)
    {
        var lines = Keys(whole).GetEnumerator();
        foreach (var wanted in Keys(part))
        {
            do
            {
                if (!lines.MoveNext()) return false;
            }
            while (lines.Current != wanted);
        }
        return true;
    }

    // What `here` becomes when a version that doesn't count changes (see Edits) has saved `there`; null when it stays as
    // it is. `taken` is what was last taken whole from there: if that's still what's here, they have only gone on
    // writing. Otherwise their copy may be an old one, so it can add lines but not take any out.
    public static string? FromOldVersion(string? here, string? there, ISet<string> had, ISet<string> added, ref string? taken)
    {
        if (Same(here, there)) return null;
        var mine = Keys(here).ToHashSet();
        if ((taken != null && Same(here, taken)) || (Covers(there, here) && !Keys(there).Any(k => had.Contains(k) && !mine.Contains(k))))
        {
            taken = there ?? "";
            return taken;
        }
        var joined = Join(here, there, had, added);
        return Same(joined, here) ? null : joined;
    }

    // `here` with the lines of `there` that are new to this computer, each after the line it follows there.
    // `had` is every line these notes have had here: one that's gone was taken out, so it stays out. `added` is
    // what came in this way before: a line still being typed over there grows instead of coming in again.
    public static string Join(string? here, string? there, ISet<string> had, ISet<string> added)
    {
        var lines = Lines(here).ToList();
        if (lines is [""]) lines.Clear();
        var found = lines.Select(_ => false).ToList(); // which of them have been come across in `there`
        var still = Keys(there).ToHashSet();
        var last = -1; // the line of `here` that the last line of `there` is, or went in as
        var gap = false;

        void Add(string line)
        {
            lines.Insert(++last, line);
            found.Insert(last, true);
        }

        foreach (var line in Lines(there))
        {
            var key = Key(line);
            if (key.Length == 0)
            {
                gap = true;
                continue;
            }

            var at = Enumerable.Range(last + 1, lines.Count - last - 1).Concat(Enumerable.Range(0, last + 1))
                .FirstOrDefault(i => !found[i] && Key(lines[i]) == key, -1);
            if (at >= 0)
            {
                found[at] = true;
                last = at;
            }
            else if (lines.Any(l => Key(l) == key))
            {
                if (!key.Any(char.IsLetterOrDigit)) Add(line); // one more ruler, like "---"
            }
            else if (!had.Contains(key))
            {
                at = lines.FindIndex(l => Key(l) is { Length: > 0 } k && added.Contains(k) && !still.Contains(k)
                    && (key.StartsWith(k, StringComparison.Ordinal) || k.StartsWith(key, StringComparison.Ordinal)));
                if (at >= 0)
                {
                    lines[at] = line;
                    found[at] = true;
                    last = at;
                }
                else
                {
                    if (gap && last >= 0 && lines[last].Trim().Length > 0) Add("");
                    Add(line);
                }
                added.Add(key);
            }
            gap = false;
        }
        return string.Join("\n", lines);
    }
}
