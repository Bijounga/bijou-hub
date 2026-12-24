using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace BijouHub.Services;

// A video's notes on Windows are a formatted document. The Mac, the phone and the daily backup have them as plain
// text, so everything in the document has to have its line there: lists, tables, links and line breaks too. And when
// the text comes back changed, whatever still reads the same keeps its formatting.
internal static partial class RichNotes
{
    // A checklist box is a control, and a saved document can't hold those: there it's one of these characters.
    public const char Unticked = '\uE000';
    public const char Ticked = '\uE001';
    private const string BulletText = "• ";

    // A paragraph (or table, or picture), or one item of a list, with the lines it is in the plain text.
    private sealed record Piece(string[] Lines, TextElement Element, TextMarkerStyle Marker = TextMarkerStyle.None);

    // ---------- Document to text ----------

    public static string PlainText(FlowDocument document) => string.Join(Environment.NewLine, Lines(document.Blocks));

    // Every paragraph, the ones inside lists and tables too.
    public static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks) => blocks.SelectMany(block => block switch
    {
        Paragraph paragraph => new[] { paragraph },
        List list => list.ListItems.SelectMany(i => Paragraphs(i.Blocks)),
        Section section => Paragraphs(section.Blocks),
        Table table => Cells(table).SelectMany(c => Paragraphs(c.Blocks)),
        _ => Enumerable.Empty<Paragraph>()
    });

    // Whether an inline is a checklist box, in the editor or in a saved document.
    public static bool IsBox(Inline inline, out bool ticked)
    {
        ticked = inline is InlineUIContainer { Child: Border { Child: System.Windows.Shapes.Path } };
        return inline is InlineUIContainer { Child: Border { Uid: "checklist-marker" } };
    }

    private static IEnumerable<string> Lines(IEnumerable<Block> blocks) => blocks.SelectMany(block => block switch
    {
        Paragraph paragraph => Text(paragraph.Inlines).Replace("\r\n", "\n").Split('\n'),
        List list => list.ListItems.SelectMany((item, i) => Lines(item, list.MarkerStyle, list.StartIndex + i)),
        Section section => Lines(section.Blocks),
        Table table => table.RowGroups.SelectMany(g => g.Rows).Select(row => string.Join("  |  ", row.Cells.Select(c => string.Join(" ", Lines(c.Blocks))))),
        _ => Enumerable.Empty<string>()
    });

    private static IEnumerable<string> Lines(ListItem item, TextMarkerStyle marker, int number)
    {
        var lines = Lines(item.Blocks).DefaultIfEmpty("").ToList();
        var bullet = marker is TextMarkerStyle.None ? "" : IsNumber(marker) ? $"{number}. " : BulletText;
        return lines.Select((line, i) => i == 0 ? bullet + line : "   " + line);
    }

    private static bool IsNumber(TextMarkerStyle marker) =>
        marker is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;

    private static IEnumerable<TableCell> Cells(Table table) => table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells);

    private static string Text(IEnumerable<Inline> inlines)
    {
        var text = new StringBuilder();
        foreach (var inline in inlines)
        {
            if (IsBox(inline, out var ticked)) text.Append(ticked ? "[x] " : "[ ] ");
            else if (inline is Run run) text.Append(run.Text.Replace(Unticked.ToString(), "[ ] ").Replace(Ticked.ToString(), "[x] "));
            else if (inline is LineBreak) text.Append('\n');
            else if (inline is Span span) text.Append(Text(span.Inlines)); // bold, italic, a link
            else if (inline is AnchoredBlock aside) text.Append(string.Join(" ", Lines(aside.Blocks)));
        }
        return text.ToString();
    }

    // ---------- Text to document ----------

    // Plain text as a document: "• " lines are a list again, and "[ ] " a checklist box.
    public static void Fill(FlowDocument document, string? text)
    {
        document.Blocks.Clear();
        if (!string.IsNullOrEmpty(text)) Put(document, NoteText.Lines(text).Select(line => FromLine(line)));
    }

    // `above`: what it comes after, if that's kept. A new line in a numbered list is one more of its items.
    private static Piece FromLine(string line, Piece? above = null)
    {
        if (above is { Element: ListItem } && IsNumber(above.Marker) && Number().Match(line) is { Success: true } number)
            return new Piece([line], new ListItem(new Paragraph(new Run(line[number.Length..]))), above.Marker);

        var bullet = line.StartsWith(BulletText, StringComparison.Ordinal);
        var words = bullet ? line[BulletText.Length..] : line;
        if (words.StartsWith("[ ] ", StringComparison.Ordinal)) words = Unticked + words[4..];
        else if (words.StartsWith("[x] ", StringComparison.Ordinal)) words = Ticked + words[4..];
        var paragraph = new Paragraph(new Run(words));
        return bullet ? new Piece([line], new ListItem(paragraph), TextMarkerStyle.Disc) : new Piece([line], paragraph);
    }

    private static void Put(FlowDocument document, IEnumerable<Piece> pieces)
    {
        List? open = null;
        foreach (var piece in pieces)
        {
            if (piece.Element is ListItem item)
            {
                (item.Parent as List)?.ListItems.Remove(item);
                if (open?.MarkerStyle != piece.Marker) document.Blocks.Add(open = new List { MarkerStyle = piece.Marker });
                open.ListItems.Add(item);
            }
            else
            {
                document.Blocks.Add((Block)piece.Element);
                open = null;
            }
        }
    }

    // ---------- Saved documents ----------

    // Null if it isn't one, or it's damaged.
    public static FlowDocument? Open(string? rich)
    {
        if (string.IsNullOrEmpty(rich)) return null;
        try
        {
            var document = new FlowDocument();
            using var package = new MemoryStream(Convert.FromBase64String(rich));
            new TextRange(document.ContentStart, document.ContentEnd).Load(package, DataFormats.XamlPackage);
            return document;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IOException or InvalidDataException or System.Windows.Markup.XamlParseException)
        {
            return null;
        }
    }

    public static string Save(FlowDocument document)
    {
        using var package = new MemoryStream();
        new TextRange(document.ContentStart, document.ContentEnd).Save(package, DataFormats.XamlPackage);
        return Convert.ToBase64String(package.ToArray());
    }

    public static bool IsEmpty(FlowDocument document) => string.IsNullOrWhiteSpace(PlainText(document)) && !document.Blocks.Any(HasPicture);

    // The notes with their words changed from `was` to `now` (see ProjectNews.Format).
    public static string? Refit(string rich, string? was, string now)
    {
        if (Open(rich) is not { } document) return null;
        var pieces = document.Blocks.SelectMany(block => block is List list
            ? list.ListItems.Select((item, i) => new Piece(Lines(item, list.MarkerStyle, list.StartIndex + i).ToArray(), item, list.MarkerStyle))
            : [new Piece(Lines([block]).ToArray(), block)]).ToList();

        var lines = NoteText.Lines(now);
        var result = new List<Piece>();
        var left = pieces.ToList(); // the ones that haven't come up yet
        for (var i = 0; i < lines.Length;)
        {
            var same = left.FirstOrDefault(p => ReadsAs(p, lines, i));
            if (same != null)
            {
                left.Remove(same);
                Tick(same, lines[i]);
            }
            result.Add(same ?? FromLine(lines[i], result.LastOrDefault()));
            i += same?.Lines.Length ?? 1;
        }

        // Pictures, and words that weren't in the plain text to begin with, weren't taken out there: they stay, after
        // whatever they came after.
        var known = NoteText.Keys(was).ToHashSet();
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (!left.Contains(piece) || !(HasPicture(piece.Element) || piece.Lines.Select(NoteText.Key).Any(k => k.Length > 0 && !known.Contains(k)))) continue;
            result.Insert(pieces.Take(i).Reverse().Select(p => result.IndexOf(p)).FirstOrDefault(at => at >= 0, -1) + 1, piece);
        }

        document.Blocks.Clear();
        Put(document, result);
        return Save(document);
    }

    // Whether a piece is what the text has from line `at` on. Ticking its box on the Mac, or a list's numbers moving up,
    // doesn't make it another line.
    private static bool ReadsAs(Piece piece, string[] lines, int at)
    {
        if (piece.Lines.Length == 0 || at + piece.Lines.Length > lines.Length) return false;
        for (var i = 0; i < piece.Lines.Length; i++)
        {
            var (mine, theirs) = (Bare(piece.Lines[i]), Bare(lines[at + i]));
            if (i == 0 && IsNumber(piece.Marker)) (mine, theirs) = (Number().Replace(mine, "1. "), Number().Replace(theirs, "1. "));
            if (mine != theirs) return false;
        }
        return true;

        static string Bare(string line) => line.TrimEnd().Replace("[x] ", "[ ] ");
    }

    private static void Tick(Piece piece, string line)
    {
        var ticked = line.Contains("[x] ");
        if (piece.Lines[0].Contains("[x] ") == ticked) return;
        var blocks = piece.Element is ListItem item ? item.Blocks.AsEnumerable() : [(Block)piece.Element];
        if (Paragraphs(blocks).FirstOrDefault() is not { } paragraph || paragraph.Inlines.OfType<Run>().FirstOrDefault(r => r.Text.IndexOfAny([Unticked, Ticked]) >= 0) is not { } box) return;
        box.Text = box.Text.Replace(ticked ? Unticked : Ticked, ticked ? Ticked : Unticked);
        new TextRange(paragraph.ContentStart, paragraph.ContentEnd).ApplyPropertyValue(Inline.TextDecorationsProperty, ticked ? TextDecorations.Strikethrough : new TextDecorationCollection());
    }

    private static bool HasPicture(TextElement element) => element switch
    {
        BlockUIContainer => true,
        ListItem item => item.Blocks.Any(HasPicture),
        Block block => block is not Paragraph paragraph ? Paragraphs([block]).Any(HasPicture) : HasPicture(paragraph.Inlines),
        _ => false
    };

    private static bool HasPicture(IEnumerable<Inline> inlines) =>
        inlines.Any(i => i is InlineUIContainer ? !IsBox(i, out _) : i is Span span && HasPicture(span.Inlines));

    [GeneratedRegex(@"^\s*\d+\. ")]
    private static partial Regex Number();
}
