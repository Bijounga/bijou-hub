using System.IO;

namespace BijouHub.Services;

// BijouHub open on two computers: each keeps the videos and the day's plan in memory, and saves them whole. So
// every video and every day carries how many changes each computer has made to it. That tells a copy with
// everything from here and more (take it) from an old one (keep what's here), and from one that was changed in
// both places (put the two together). Versions before 1.53.2 leave the counts out.
public static class Edits
{
    // The other copy, compared with the one here.
    public enum Copy { Same, Newer, Older, Both }

    private static string? _here;

    // This computer's name in the counts: made up once, and kept on this computer only.
    public static string Here => _here ??= NameThisComputer();

    public static Copy Compare(IReadOnlyDictionary<string, int>? here, IReadOnlyDictionary<string, int>? there)
    {
        bool more = false, less = false;
        foreach (var computer in (here?.Keys ?? []).Union(there?.Keys ?? []))
        {
            var (a, b) = (Of(here, computer), Of(there, computer));
            more |= b > a;
            less |= b < a;
        }
        return more ? less ? Copy.Both : Copy.Newer : less ? Copy.Older : Copy.Same;
    }

    // Whether `there` was made with everything counted in `here` known.
    public static bool Knows(IReadOnlyDictionary<string, int>? there, IReadOnlyDictionary<string, int>? here) =>
        Compare(here, there) is Copy.Same or Copy.Newer;

    public static Dictionary<string, int> Add(IReadOnlyDictionary<string, int>? counts, string computer)
    {
        var added = counts == null ? new Dictionary<string, int>() : new Dictionary<string, int>(counts);
        added[computer] = Of(counts, computer) + 1;
        return added;
    }

    // Everything either copy knows of.
    public static Dictionary<string, int>? Join(IReadOnlyDictionary<string, int>? a, IReadOnlyDictionary<string, int>? b)
    {
        if (a == null && b == null) return null;
        return (a?.Keys ?? []).Union(b?.Keys ?? []).ToDictionary(c => c, c => Math.Max(Of(a, c), Of(b, c)));
    }

    private static int Of(IReadOnlyDictionary<string, int>? counts, string computer) =>
        counts != null && counts.TryGetValue(computer, out var count) ? count : 0;

    private static string NameThisComputer()
    {
        var made = Guid.NewGuid().ToString("N")[..8];
        try
        {
            var file = Path.Combine(DataPaths.LocalDir, "computer-id.txt");
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } known) return known;
            File.WriteAllText(file, made);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a new name each time BijouHub opens still counts right
        }
        return made;
    }
}
