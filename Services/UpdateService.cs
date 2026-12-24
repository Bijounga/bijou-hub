using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace BijouHub.Services;

public record UpdateInfo(string Version, string DownloadUrl);

public static class UpdateService
{
    private const string RepoOwner = "Bijounga";
    private const string RepoName = "bijou-hub";

    // Looking for an update gives up quickly. Fetching one is 190 MB: that takes as long as the connection
    // needs, and only stops when nothing has come in for a while.
    private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient Downloads = CreateClient(Timeout.InfiniteTimeSpan);
    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(30);

    // Where releases are listed. Tests can use a list of their own, on this computer only.
    private static readonly string Feed = Environment.GetEnvironmentVariable("BIJOUHUB_UPDATE_FEED") is { } test && test.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)
        ? test
        : $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BijouHub-Updater", GetCurrentVersion()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static string GetCurrentVersion() =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public static async Task<UpdateInfo?> CheckForUpdateAsync()
    {
        try
        {
            var json = await Http.GetStringAsync(Feed);

            using var doc = JsonDocument.Parse(json);
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var latestVersionText = tag.TrimStart('v', 'V');

            if (!Version.TryParse(latestVersionText, out var latest)) return null;
            if (!Version.TryParse(GetCurrentVersion(), out var current)) return null;
            if (latest <= current) return null;

            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (name.Equals("BijouHub.exe", StringComparison.OrdinalIgnoreCase))
                    return new UpdateInfo(latestVersionText, asset.GetProperty("browser_download_url").GetString()!);
            }
            return null;
        }
        catch
        {
            // No network, no releases yet, rate-limited, etc. — silently skip the check.
            return null;
        }
    }

    // Downloads the new exe, then hands off to a spawned script that waits for this process
    // to exit before swapping the file in place, since Windows won't let a running exe
    // overwrite itself. `progress` hears how much has arrived, in percent.
    //
    // It's put beside the old one, so the swap is only a rename: all or nothing. And it's tried for
    // half a minute, because something like a virus scanner can have either file open for a moment.
    public static async Task DownloadAndApplyAsync(string downloadUrl, IProgress<int>? progress = null)
    {
        var exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown process path");
        var newExePath = exePath + ".new";
        try
        {
            await Task.Run(() => DownloadAsync(downloadUrl, newExePath, progress));
        }
        catch
        {
            try { File.Delete(newExePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next download replaces it */ }
            throw;
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), "bijouhub_apply_update.bat");
        var pid = Environment.ProcessId;
        var windows = Environment.SystemDirectory; // other tools have a "find" and a "timeout" too
        var script = $"""
            @echo off
            set tries=0
            :wait
            "{windows}\tasklist.exe" /fi "PID eq {pid}" | "{windows}\find.exe" "{pid}" >nul
            if not errorlevel 1 (
                "{windows}\timeout.exe" /t 1 /nobreak >nul
                goto wait
            )
            :swap
            move /y "{newExePath}" "{exePath}" >nul 2>nul
            if not errorlevel 1 goto start
            set /a tries+=1
            if %tries% lss 30 (
                "{windows}\timeout.exe" /t 1 /nobreak >nul
                goto swap
            )
            :start
            start "" "{exePath}"
            del "%~f0"
            """;
        await File.WriteAllTextAsync(scriptPath, script);

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = scriptPath,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
        });

        App.Quitting = true;
        System.Windows.Application.Current.Shutdown();
    }

    // The whole file or an error: half an exe swapped in would leave a BijouHub that can't start, or update.
    private static async Task DownloadAsync(string url, string path, IProgress<int>? progress)
    {
        using var stall = new CancellationTokenSource(Stalled);
        try
        {
            using var response = await Downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? throw new IOException("The download didn't say how big it is.");
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var file = File.Create(path);
            var buffer = new byte[1 << 17];
            var (done, shown) = (0L, -1);
            while (await source.ReadAsync(buffer, stall.Token) is var read and > 0)
            {
                stall.CancelAfter(Stalled);
                await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                done += read;
                if ((int)(done * 100 / total) is var percent && percent != shown) progress?.Report(shown = percent);
            }
            if (done != total) throw new IOException("The download stopped partway. Click Update to try again.");
        }
        catch (HttpIOException)
        {
            throw new IOException("The download stopped partway. Click Update to try again.");
        }
        catch (OperationCanceledException)
        {
            throw new IOException("The download stopped coming in. Check the connection, then click Update to try again.");
        }
    }
}
