using Android.App;
using Android.App.Job;
using Android.Content;

namespace BijouHub.Droid;

// Syncs without the app open: right after something is ticked or added on the widget, and every half
// hour while the widget is up. Android runs it when there's a connection, and tries again if it fails.
[Service(Name = "com.bijounga.bijouhub.TaskSync", Permission = "android.permission.BIND_JOB_SERVICE", Exported = false)]
public class TaskSync : JobService
{
    private const int SoonId = 1;
    private const int PeriodicId = 2;
    private const long HalfHour = 30 * 60 * 1000;

    private static JobScheduler Scheduler(Context context) => (JobScheduler)context.GetSystemService(JobSchedulerService)!;

    private static JobInfo.Builder Job(Context context, int id) =>
        new JobInfo.Builder(id, new ComponentName(context, Java.Lang.Class.FromType(typeof(TaskSync))))
            .SetRequiredNetworkType(NetworkType.Any)!;

    public static void Soon(Context context)
    {
        // Asking first for it to run at once; Android limits how often, so fall back to an ordinary one.
        if (Scheduler(context).Schedule(Job(context, SoonId).SetExpedited(true)!.Build()!) == JobScheduler.ResultFailure)
            Scheduler(context).Schedule(Job(context, SoonId).Build()!);
    }

    public static void Periodically(Context context)
    {
        // Scheduling it again would start its half hour over.
        if (Scheduler(context).GetPendingJob(PeriodicId) == null)
            Scheduler(context).Schedule(Job(context, PeriodicId).SetPeriodic(HalfHour)!.Build()!);
    }

    public static void Stop(Context context) => Scheduler(context).Cancel(PeriodicId);

    public override bool OnStartJob(JobParameters? parameters)
    {
        _ = Run(parameters!);
        return true;
    }

    public override bool OnStopJob(JobParameters? parameters) => true;

    private async Task Run(JobParameters parameters)
    {
        var again = false;
        try
        {
            // Null until the app has been signed in once.
            if (await SignIn.TokenAsync(this) is { } token)
                await PhoneData.Shared.SyncAsync(new Drive(token, "BijouHub"), token);
        }
        catch (Exception e)
        {
            Android.Util.Log.Warn("BijouHub", e.ToString());
            again = true;
        }
        HomeWidget.RefreshAll(this);
        JobFinished(parameters, again);
    }
}
