using System.Collections.Concurrent;
using System.IO;
using System.Text;

namespace BijouHub.Services;

// Files in the sync folder, which is often a cloud drive's. The sync client can hold one for a moment, and
// the whole folder drops out while Google Drive restarts itself to update. Neither means the file is empty:
// taking it that way, and then saving, is how everything that was in it gets lost.
public static class SyncedFile
{
    // How soon a save that couldn't go through is tried again.
    public static TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(5);

    private sealed class Slot
    {
        public string? Waiting;
        public Func<bool>? MayReplace;
        public Action<Mark>? Saved;
        public bool Retrying;
    }

    // Which version of a file it is, to notice when something else has written it. Null while there's no file.
    public sealed record Mark(DateTime Written, long Length);

    public static Mark? MarkOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new Mark(info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly ConcurrentDictionary<string, Slot> Slots = new(StringComparer.OrdinalIgnoreCase);

    // What's in the file ("" if there isn't one yet), or null when it can't be read right now: keep what you
    // have and look again later. `patient` waits a few seconds for it, for when there's nothing yet to keep.
    public static string? Read(string path, bool patient = false)
    {
        for (var tries = patient ? 30 : 3; ; tries--)
        {
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path);
                if (Directory.Exists(Path.GetDirectoryName(path))) return "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // held by something else: again in a moment
            }
            if (tries <= 1) return null;
            Thread.Sleep(100);
        }
    }

    // For the first read, with nothing to fall back on: better to stop here than to go on as if there were nothing.
    public static string ReadOrThrow(string path) =>
        Read(path, patient: true) ?? throw new IOException($"{path} can't be read right now.");

    // Saves it now, or keeps trying in the background until it can. False: it isn't saved yet. `mayReplace` is asked
    // each time first: while it says no, the file has something in it that has to be taken in before it's replaced.
    // `saved` is told which version of the file it became, unless something else has already written it again.
    public static bool Write(string path, string contents, Func<bool>? mayReplace = null, Action<Mark>? saved = null)
    {
        var slot = Slots.GetOrAdd(path, _ => new Slot());
        lock (slot)
        {
            slot.Waiting = contents; // newer than anything that was still waiting
            slot.MayReplace = mayReplace;
            slot.Saved = saved;
            if (TryWrite(path, slot)) return true;
            if (!slot.Retrying)
            {
                slot.Retrying = true;
                _ = RetryAsync(path, slot);
            }
            return false;
        }
    }

    // A save is still waiting, so what's in memory is newer than the file.
    public static bool IsWaiting(string path) => Slots.TryGetValue(path, out var slot) && slot.Waiting != null;

    // One more try for everything still waiting, on the way out. Leaving doesn't wait for a drive that's stuck.
    public static void Flush()
    {
        foreach (var (path, slot) in Slots)
        {
            if (!Monitor.TryEnter(slot, TimeSpan.FromSeconds(2))) continue;
            try { TryWrite(path, slot); }
            finally { Monitor.Exit(slot); }
        }
    }

    // What still couldn't be saved on the way out, because the drive was already gone, waits on this computer and goes in
    // the next time.
    public static string LeftoverOf(string path) => Path.Combine(DataPaths.LocalDir, "unsaved-" + Path.GetFileName(path));

    public static void KeepLeftover(string path, string contents)
    {
        try { AtomicFile.WriteAllText(LeftoverOf(path), contents); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write($"Couldn't keep what wasn't saved to {path}: {e.Message}"); }
    }

    // Once what it holds is in the file again.
    public static void DropLeftover(string path)
    {
        try { File.Delete(LeftoverOf(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* putting it in twice changes nothing */ }
    }

    // A damaged file mustn't stop BijouHub opening, or be gone once something new is saved: a copy stays beside it.
    public static void KeepDamaged(string path)
    {
        try { File.Copy(path, path + $".damaged-{DateTime.Now:yyyyMMdd-HHmmss}", true); }
        catch { /* the copy is a courtesy */ }
    }

    private static bool TryWrite(string path, Slot slot)
    {
        if (slot.Waiting == null) return true;
        if (slot.MayReplace?.Invoke() == false) return false;
        try
        {
            AtomicFile.WriteAllText(path, slot.Waiting);
            if (slot.Saved != null && MarkOf(path) is { } mark && mark.Length == Encoding.UTF8.GetByteCount(slot.Waiting)) slot.Saved(mark);
            slot.Waiting = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!slot.Retrying) ErrorLog.Write($"Couldn't save {path} yet, trying again until it works: {e.Message}");
            return false;
        }
    }

    private static async Task RetryAsync(string path, Slot slot)
    {
        while (true)
        {
            await Task.Delay(RetryAfter).ConfigureAwait(false);
            lock (slot)
            {
                if (!TryWrite(path, slot)) continue;
                slot.Retrying = false;
                return;
            }
        }
    }
}
