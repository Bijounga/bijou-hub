using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;

namespace BijouHub.Droid;

// The phone app's releases are the ones tagged android-vX.Y.Z on GitHub. They're marked pre-release
// so the PC and Mac updaters, which ask for the latest full release, never see them.
public static class Updater
{
    private const string ReleasesUrl = "https://api.github.com/repos/Bijounga/bijou-hub/releases?per_page=50";
    private const string TagPrefix = "android-v";

    private static readonly HttpClient Http = CreateClient();

    public record Release(Version Version, string Url);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BijouHub-Android");
        return client;
    }

    public static Version Current(Context context) =>
        Version.TryParse(context.PackageManager!.GetPackageInfo(context.PackageName!, (PackageInfoFlags)0)!.VersionName, out var v)
            ? v : new Version(0, 0, 0);

    // The newest release above this one, or null (also when offline).
    public static async Task<Release?> CheckAsync(Context context)
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(ReleasesUrl));
            Release? best = null;
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                var tag = release.GetProperty("tag_name").GetString() ?? "";
                if (!tag.StartsWith(TagPrefix) || !Version.TryParse(tag[TagPrefix.Length..], out var version)) continue;
                if (version <= Current(context) || (best != null && version <= best.Version)) continue;

                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                    if (asset.GetProperty("name").GetString()!.EndsWith(".apk"))
                        best = new Release(version, asset.GetProperty("browser_download_url").GetString()!);
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    // Downloads the APK and hands it to Android, which asks the user before installing over this one.
    public static async Task InstallAsync(Context context, Release release)
    {
        var bytes = await Http.GetByteArrayAsync(release.Url);

        var installer = context.PackageManager!.PackageInstaller;
        var id = installer.CreateSession(new PackageInstaller.SessionParams(PackageInstallMode.FullInstall));
        using var session = installer.OpenSession(id);
        using (var stream = session.OpenWrite("BijouHub.apk", 0, bytes.Length))
        {
            await stream.WriteAsync(bytes);
            session.Fsync(stream);
        }

        var result = new Intent(context, typeof(InstallReceiver));
        var pending = PendingIntent.GetBroadcast(context, id, result, PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent)!;
        session.Commit(pending.IntentSender);
    }
}

[BroadcastReceiver(Exported = false)]
public class InstallReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, -999);
        if (status == PackageInstallStatus.PendingUserAction)
        {
#pragma warning disable CA1422
            var confirm = (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent);
#pragma warning restore CA1422
            if (confirm == null) return;
            confirm.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(confirm);
        }
        else if (status != PackageInstallStatus.Success)
            Android.Widget.Toast.MakeText(context, "The update didn't install: " + intent.GetStringExtra(PackageInstaller.ExtraStatusMessage), Android.Widget.ToastLength.Long)!.Show();
    }
}
