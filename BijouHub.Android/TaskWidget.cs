using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Views;
using Android.Widget;
using BijouHub.Models;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// The home screen widget: the same lists as the Tasks tab. Chips switch lists, a box ticks (ticked
// ones stay at the bottom for the day, so a slip can be taken back), and the bar adds one.
[BroadcastReceiver(Name = "com.bijounga.bijouhub.TaskWidget", Label = "BijouHub tasks", Exported = false)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/tasks_widget_info")]
public class TaskWidget : HomeWidget
{
    private const string ScopeAction = "com.bijounga.bijouhub.SCOPE";
    private const string TickAction = "com.bijounga.bijouhub.TICK";
    private const string ScopeExtra = "scope";
    private const string KeyExtra = "key";
    private const string DoneExtra = "done";

    private static readonly int[] Chips =
        { Resource.Id.chip0, Resource.Id.chip1, Resource.Id.chip2, Resource.Id.chip3, Resource.Id.chip4 };

    private static ISharedPreferences Settings(Context context) => context.GetSharedPreferences("widget", FileCreationMode.Private)!;

    public override void OnReceive(Context? context, Intent? intent)
    {
        base.OnReceive(context, intent);
        if (context == null || intent == null) return;
        switch (intent.Action)
        {
            case ScopeAction:
                var widget = intent.GetIntExtra(AppWidgetManager.ExtraAppwidgetId, 0);
                Settings(context).Edit()!.PutString("scope" + widget, intent.GetStringExtra(ScopeExtra))!.Apply();
                Draw(context, widget);
                break;
            case TickAction:
                var data = PhoneData.Shared;
                var key = intent.GetStringExtra(KeyExtra);
                if (data.Tasks.FirstOrDefault(t => t.StableKey == key) is not { } task) break;
                data.TickTask(task, intent.GetBooleanExtra(DoneExtra, true));
                RefreshAll(context);
                TaskSync.Soon(context);
                break;
        }
    }

    protected override void Draw(Context context, int widget)
    {
        var data = PhoneData.Shared;
        var look = Look.Load(context);
        var scope = Settings(context).GetString("scope" + widget, "*")!;
        var views = new RemoteViews(context.PackageName, look.Nerv ? Resource.Layout.tasks_widget_nerv : Resource.Layout.tasks_widget);

        for (var i = 0; i < TaskLists.Scopes.Length; i++)
        {
            var (chip, label) = TaskLists.Scopes[i];
            var on = chip == scope;
            views.SetTextViewText(Chips[i], $"{label} {data.Open(chip).Count()}");
            views.SetInt(Chips[i], "setBackgroundResource", look.Nerv
                ? on ? Resource.Drawable.chip_on_nerv : Resource.Drawable.chip_off_nerv
                : on ? Resource.Drawable.chip_on : Resource.Drawable.chip_off);
            views.SetTextColor(Chips[i], on ? look.Accent : look.Muted);
            var pick = Own(context, ScopeAction, widget, "scope/" + i).PutExtra(ScopeExtra, chip);
            views.SetOnClickPendingIntent(Chips[i], PendingIntent.GetBroadcast(context, 0, pick, Fixed));
        }

        var rows = new RemoteViews.RemoteCollectionItems.Builder().SetHasStableIds(false)!.SetViewTypeCount(1)!;
        var open = data.Open(scope).ToList();
        var done = data.DoneToday(scope).Take(5).ToList();
        foreach (var (task, at) in open.Concat(done).Select((t, i) => (t, i)))
            rows.AddItem(at, Row(context, task, scope));
        views.SetRemoteAdapter(Resource.Id.list, rows.Build()!);
        views.SetViewVisibility(Resource.Id.empty, open.Count + done.Count == 0 ? ViewStates.Visible : ViewStates.Gone);
        views.SetTextViewText(Resource.Id.empty, data.Synced == null ? "Open BijouHub and sign in." : "Nothing left here.");

        views.SetPendingIntentTemplate(Resource.Id.list,
            PendingIntent.GetBroadcast(context, 0, Own(context, TickAction, widget, "tick"), Fillable));
        views.SetOnClickPendingIntent(Resource.Id.add, AddBox(context, widget, "add", ScopeExtra, scope));
        Corner(context, views, widget, "Tasks");

        AppWidgetManager.GetInstance(context)!.UpdateAppWidget(widget, views);
    }

    private static RemoteViews Row(Context context, DailyGoal task, string scope)
    {
        var look = Look.Now;
        var row = new RemoteViews(context.PackageName, look.Nerv ? Resource.Layout.tasks_widget_row_nerv : Resource.Layout.tasks_widget_row);
        row.SetImageViewResource(Resource.Id.box, look.Nerv
            ? task.Done ? Resource.Drawable.box_done_nerv : Resource.Drawable.box_empty_nerv
            : task.Done ? Resource.Drawable.box_done : Resource.Drawable.box_empty);
        row.SetViewVisibility(Resource.Id.star, task.Starred ? ViewStates.Visible : ViewStates.Gone);
        row.SetTextViewText(Resource.Id.title, task.Text);
        row.SetTextColor(Resource.Id.title, task.Done ? Ui.Muted : Ui.Ink);
        row.SetContentDescription(Resource.Id.tick, (task.Done ? "Untick " : "Tick ") + task.Text);

        var due = DateTime.TryParse(task.Due, out var day) ? day.ToString("MMM d") : "";
        row.SetTextViewText(Resource.Id.due, due);
        row.SetViewVisibility(Resource.Id.due, due.Length > 0 ? ViewStates.Visible : ViewStates.Gone);
        row.SetTextViewText(Resource.Id.project, task.ProjectName ?? "");

        row.SetOnClickFillInIntent(Resource.Id.tick,
            new Intent().PutExtra(KeyExtra, task.StableKey).PutExtra(DoneExtra, !task.Done));
        return row;
    }
}
