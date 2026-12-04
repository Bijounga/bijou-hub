using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Widget;

namespace BijouHub.Droid;

// What the three home screen widgets (tasks, videos, notes) have in common: keeping up to date while
// any of them is out, a refresh button, and ways into the app.
public abstract class HomeWidget : AppWidgetProvider
{
    private const string RefreshAction = "com.bijounga.bijouhub.REFRESH";

    protected const PendingIntentFlags Fixed = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;

    // For lists: filled in by whichever row is tapped, so it has to be changeable.
    protected const PendingIntentFlags Fillable = PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent;

    protected abstract void Draw(Context context, int widget);

    private static ComponentName Component(Context context, Type kind) => new(context, Java.Lang.Class.FromType(kind));

    private static int[] Ids(Context context, Type kind) =>
        AppWidgetManager.GetInstance(context)!.GetAppWidgetIds(Component(context, kind)) ?? Array.Empty<int>();

    public static bool IsOnHomeScreen(Context context, Type kind) => Ids(context, kind).Length > 0;

    // False when this home screen can't take a widget this way.
    public static bool Pin(Context context, Type kind)
    {
        var manager = AppWidgetManager.GetInstance(context)!;
        return manager.IsRequestPinAppWidgetSupported && manager.RequestPinAppWidget(Component(context, kind), null, null);
    }

    private static HomeWidget[] All() => new HomeWidget[] { new TaskWidget(), new VideoWidget(), new NoteWidget() };

    public static void RefreshAll(Context context)
    {
        foreach (var kind in All())
            foreach (var id in Ids(context, kind.GetType())) kind.Draw(context, id);
    }

    public override void OnUpdate(Context? context, AppWidgetManager? manager, int[]? ids)
    {
        if (context == null || ids == null) return;
        foreach (var id in ids) Draw(context, id);
        // Also how the half-hourly check for changes comes back after a restart.
        TaskSync.Periodically(context);
        TaskSync.Soon(context);
    }

    // The last widget of one kind went; the others still want checking.
    public override void OnDisabled(Context? context)
    {
        if (context != null && All().All(kind => Ids(context, kind.GetType()).Length == 0)) TaskSync.Stop(context);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context != null && intent?.Action == RefreshAction) TaskSync.Soon(context);
    }

    // An intent back to this widget. The address is part of what tells one button's intent from another's.
    protected Intent Own(Context context, string action, int widget, string path) =>
        new Intent(context, GetType()).SetAction(action)
            .SetData(Android.Net.Uri.Parse($"bijouhub://widget/{widget}/{path}"))!
            .PutExtra(AppWidgetManager.ExtraAppwidgetId, widget)!;

    protected static Intent App(Context context, int widget, string tab) =>
        new Intent(context, typeof(MainActivity))
            .SetData(Android.Net.Uri.Parse($"bijouhub://widget/{widget}/open"))!
            .PutExtra("tab", tab)!
            .AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);

    // The little box over the home screen for typing something in.
    protected static PendingIntent AddBox(Context context, int widget, string path, string key, string value)
    {
        var add = new Intent(context, typeof(QuickAdd))
            .SetData(Android.Net.Uri.Parse($"bijouhub://widget/{widget}/{path}"))!
            .PutExtra(key, value)!
            .AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTask);
        return PendingIntent.GetActivity(context, 0, add, Fixed)!;
    }

    // The refresh and open buttons at the bottom of each.
    protected void Corner(Context context, RemoteViews views, int widget, string tab)
    {
        views.SetOnClickPendingIntent(Resource.Id.refresh,
            PendingIntent.GetBroadcast(context, 0, Own(context, RefreshAction, widget, "refresh"), Fixed));
        views.SetOnClickPendingIntent(Resource.Id.open, PendingIntent.GetActivity(context, 0, App(context, widget, tab), Fixed));
    }
}
