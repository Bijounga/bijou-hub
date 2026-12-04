using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Views;
using Android.Widget;

namespace BijouHub.Droid;

// The notepad on the home screen: read it, and add a line without opening the app.
[BroadcastReceiver(Name = "com.bijounga.bijouhub.NoteWidget", Label = "BijouHub notes", Exported = false)]
[IntentFilter(new[] { AppWidgetManager.ActionAppwidgetUpdate })]
[MetaData("android.appwidget.provider", Resource = "@xml/notes_widget_info")]
public class NoteWidget : HomeWidget
{
    protected override void Draw(Context context, int widget)
    {
        var data = PhoneData.Shared;
        var look = Look.Load(context);
        var views = new RemoteViews(context.PackageName, look.Nerv ? Resource.Layout.notes_widget_nerv : Resource.Layout.notes_widget);
        var row = look.Nerv ? Resource.Layout.notes_widget_row_nerv : Resource.Layout.notes_widget_row;

        // A row per line, so a long notepad scrolls.
        var text = data.Pad.Replace("\r\n", "\n").Trim();
        var lines = text.Length == 0 ? Array.Empty<string>() : text.Split('\n').Take(200).ToArray();
        var rows = new RemoteViews.RemoteCollectionItems.Builder().SetHasStableIds(false)!.SetViewTypeCount(1)!;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = new RemoteViews(context.PackageName, row);
            line.SetTextViewText(Resource.Id.title, lines[i]);
            line.SetOnClickFillInIntent(Resource.Id.title, new Intent());
            rows.AddItem(i, line);
        }
        views.SetRemoteAdapter(Resource.Id.list, rows.Build()!);
        views.SetViewVisibility(Resource.Id.empty, lines.Length == 0 ? ViewStates.Visible : ViewStates.Gone);
        views.SetTextViewText(Resource.Id.empty, data.Synced == null ? "Open BijouHub and sign in." : "Your notepad is empty.");

        views.SetPendingIntentTemplate(Resource.Id.list, PendingIntent.GetActivity(context, 0, App(context, widget, "Notes"), Fillable));
        views.SetOnClickPendingIntent(Resource.Id.add, AddBox(context, widget, "note", "note", "yes"));
        Corner(context, views, widget, "Notes");
        AppWidgetManager.GetInstance(context)!.UpdateAppWidget(widget, views);
    }
}
