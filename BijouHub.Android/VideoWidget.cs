using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Views;
using Android.Widget;
using BijouHub.Models;

namespace BijouHub.Droid;

// How far along each video is, and what's next on it. Tapping one opens it in the app.
[BroadcastReceiver(Name = "com.bijounga.bijouhub.VideoWidget", Label = "BijouHub videos", Exported = false)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/videos_widget_info")]
public class VideoWidget : HomeWidget
{
    protected override void Draw(Context context, int widget)
    {
        var data = PhoneData.Shared;
        var look = Look.Load(context);
        var views = new RemoteViews(context.PackageName, look.Nerv ? Resource.Layout.videos_widget_nerv : Resource.Layout.videos_widget);

        // As in the app: the main one first, then the furthest along.
        var projects = data.Projects.OrderByDescending(p => p.IsMain).ThenByDescending(p => p.Completion).Take(20).ToList();
        var rows = new RemoteViews.RemoteCollectionItems.Builder().SetHasStableIds(false)!.SetViewTypeCount(1)!;
        for (var i = 0; i < projects.Count; i++) rows.AddItem(i, Row(context, projects[i], look));
        views.SetRemoteAdapter(Resource.Id.list, rows.Build()!);
        views.SetViewVisibility(Resource.Id.empty, projects.Count == 0 ? ViewStates.Visible : ViewStates.Gone);
        views.SetTextViewText(Resource.Id.empty, data.Synced == null ? "Open BijouHub and sign in." : "No projects yet.");

        views.SetPendingIntentTemplate(Resource.Id.list, PendingIntent.GetActivity(context, 0, App(context, widget, "Videos"), Fillable));
        views.SetOnClickPendingIntent(Resource.Id.add, PendingIntent.GetActivity(context, 0, App(context, widget, "Videos"), Fixed));
        Corner(context, views, widget, "Videos");
        AppWidgetManager.GetInstance(context)!.UpdateAppWidget(widget, views);
    }

    private static RemoteViews Row(Context context, Project project, Look look)
    {
        var row = new RemoteViews(context.PackageName, look.Nerv ? Resource.Layout.videos_widget_row_nerv : Resource.Layout.videos_widget_row);
        var started = project.IsMain || project.Completion > 0;
        var next = project.NextIncompleteGoal();
        row.SetViewVisibility(Resource.Id.star, project.IsMain ? ViewStates.Visible : ViewStates.Gone);
        row.SetTextViewText(Resource.Id.title, project.Name);
        row.SetTextColor(Resource.Id.title, started ? look.Ink : look.Muted);
        row.SetTextViewText(Resource.Id.percent, started ? project.CompletionPercentText : "");
        row.SetProgressBar(Resource.Id.bar, 1000, (int)(Math.Clamp(project.Completion, 0, 1) * 1000), false);
        row.SetViewVisibility(Resource.Id.bar, started ? ViewStates.Visible : ViewStates.Gone);
        row.SetTextViewText(Resource.Id.next, next == null ? "" : "Next: " + next.Name);
        row.SetViewVisibility(Resource.Id.next, started && next != null ? ViewStates.Visible : ViewStates.Gone);
        row.SetOnClickFillInIntent(Resource.Id.row, new Intent().PutExtra("project", project.Id));
        return row;
    }
}
