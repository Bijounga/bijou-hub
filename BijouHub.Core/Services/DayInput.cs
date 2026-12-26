using System.Globalization;
using System.Text.RegularExpressions;

namespace BijouHub.Services;

// Reads what someone says is on today: "class 2-4pm, gym at 6, call mom". With a time it's something fixed on the
// calendar; without one it's a task for the day.
public static partial class DayInput
{
    public sealed record Item(string Text, DateTime? Start, DateTime? End);

    public static List<Item> Read(string? text, DateTime now) =>
        (text ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => One(part, now)).OfType<Item>().ToList();

    private static Item? One(string text, DateTime now)
    {
        if (Range().Match(text) is { Success: true } range && !(Digits(range, "a") && Digits(range, "b") && (Numbered().IsMatch(text[..range.Index]) || Counted().IsMatch(text[(range.Index + range.Length)..])))
            && Between(range, now) is { } span)
            return Named(text, range, span.Start, span.End);

        if (Single().Match(text) is { Success: true } single && Clock(single, "a", null) is { } at)
        {
            var start = Bare(single, "a") ? Ahead(at, now) : now.Date.Add(at);
            var minutes = Length().Match(text[(single.Index + single.Length)..]) is { Success: true } length ? DurationText.TryParseMinutes(length.Groups[1].Value) : null;
            var rest = minutes == null ? text : text[..(single.Index + single.Length)] + Length().Replace(text[(single.Index + single.Length)..], "", 1);
            return Named(rest, single, start, start.AddMinutes(Math.Clamp(minutes ?? 60, 15, 12 * 60)));
        }
        return text.Any(char.IsLetterOrDigit) ? new Item(Upper(text), null, null) : null;
    }

    private static Item? Named(string text, Match time, DateTime start, DateTime end)
    {
        var name = $"{text[..time.Index].TrimEnd()} {text[(time.Index + time.Length)..].TrimStart()}".Trim(' ', '-', '–', ':', '.');
        var midnight = start.Date.AddDays(1);
        return new Item(name.Length == 0 ? "Busy" : Upper(name), start, end > midnight ? midnight : end);
    }

    private static (DateTime Start, DateTime End)? Between(Match m, DateTime now)
    {
        // "2-4pm" means both; "11-1pm" starts in the morning.
        if (Clock(m, "a", null) is not { } a || Clock(m, "b", null) is not { } b) return null;
        if (Bare(m, "a") && !Bare(m, "b"))
        {
            var start = Clock(m, "a", m.Groups["bm"].Value) ?? a;
            if (start >= b) start = Clock(m, "a", "am") ?? a;
            return start < b ? (now.Date.Add(start), now.Date.Add(b)) : null;
        }
        var from = Bare(m, "a") ? Ahead(a, now, b) : now.Date.Add(a);
        var to = now.Date.Add(b);
        while (to <= from) to = to.AddHours(Bare(m, "b") ? 12 : 24);
        return (from, to);
    }

    // "at 6" with no am or pm: the hours people are up for (7 to 11 are the morning), and the evening once that's gone by.
    private static DateTime Ahead(TimeSpan at, DateTime now, TimeSpan? end = null)
    {
        var time = now.Date.Add(at);
        var over = end is { } e && e > at ? now.Date.Add(e) : time;
        return over <= now && at.Hours < 12 ? time.AddHours(12) : time;
    }

    private static bool Bare(Match m, string which) =>
        m.Groups[which + "m"].Value.Length == 0 && m.Groups[which].Value is not ("noon" or "midnight") && !(int.TryParse(m.Groups[which].Value, out var h) && h > 12);

    // Just a number: no colon, no am or pm.
    private static bool Digits(Match m, string which) => m.Groups[which + "m"].Value.Length == 0 && !m.Groups[which + "n"].Success && char.IsDigit(m.Groups[which].Value[0]);

    private static TimeSpan? Clock(Match m, string which, string? half)
    {
        var word = m.Groups[which].Value.ToLowerInvariant();
        if (word == "noon") return TimeSpan.FromHours(12);
        if (word == "midnight") return TimeSpan.FromHours(which == "b" ? 24 : 0);
        if (!int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)) return null;
        var minute = m.Groups[which + "n"].Success ? int.Parse(m.Groups[which + "n"].Value, CultureInfo.InvariantCulture) : 0;
        var said = (half ?? m.Groups[which + "m"].Value).ToLowerInvariant();
        if (hour > 23 || minute > 59 || (said.Length > 0 && hour is 0 or > 12)) return null;
        if (said.StartsWith('p')) hour = hour % 12 + 12;
        else if (said.StartsWith('a')) hour %= 12;
        else if (hour is >= 1 and <= 6) hour += 12;
        return new TimeSpan(hour, minute, 0);
    }

    private static string Upper(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private const string HalfA = @"(?:\s*(?<am>[ap]\.?m\.?)|(?<am>[ap]))?";
    private const string TimeA = @"(?<a>\d{1,2}|noon|midnight)(?::(?<an>\d{2}))?(?:\s*(?<am>[ap]\.?m\.?)|(?<am>[ap]))?";
    private const string TimeB = @"(?<b>\d{1,2}|noon|midnight)(?::(?<bn>\d{2}))?(?:\s*(?<bm>[ap]\.?m\.?)|(?<bm>[ap]))?";

    [GeneratedRegex(@"(?:\b(?:from|at)\s+)?(?<![\w:/])" + TimeA + @"\s*(?:-|–|to|until|till)\s*" + TimeB + @"(?![\w/])", RegexOptions.IgnoreCase)]
    private static partial Regex Range();

    // A lone number is only a time after "at", with a colon, or with am or pm: "problem set 9" has none.
    [GeneratedRegex(@"\b(?:at|@)\s*" + TimeA + @"(?![\w/:])|(?<![\w:/])(?<a>\d{1,2}):(?<an>\d{2})" + HalfA + @"(?![\w/])|(?<![\w:/])(?<a>\d{1,2})(?:\s*(?<am>[ap]\.?m\.?)|(?<am>[ap]))(?![\w/])|\b(?<a>noon)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Single();

    [GeneratedRegex(@"^\s*(?:for\s+|\()?(\d+(?:\.\d+)?\s*(?:h(?:ours?|rs?)?|m(?:in(?:ute)?s?)?)(?:\s*\d+\s*m(?:in(?:ute)?s?)?)?)\)?(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Length();

    // "chapter 3-4" and "pages 10-12" aren't times.
    [GeneratedRegex(@"\b(?:ch|chapters?|pp?|pgs?|pages?|problems?|questions?|qs?|ex|exercises?|sections?|parts?|units?|weeks?|lessons?|modules?|episodes?|eps?|levels?|scenes?|shots?|steps?|sets?|shorts?|clips?|lab|labs|#)\.?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^\s*(?:pages?|chapters?|min|mins|minutes?|hours?|hrs?|reps?|times|x|videos?|clips?|shots?|problems?|questions?|things?|ideas?|takes?|%)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Counted();
}
