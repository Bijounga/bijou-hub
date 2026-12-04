using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// The small box the widgets' "Add" bars open, over the home screen, with the keyboard up.
[Activity(Label = "Add", Theme = "@android:style/Theme.DeviceDefault.Dialog.NoActionBar",
    TaskAffinity = "", ExcludeFromRecents = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = SoftInput.StateAlwaysVisible | SoftInput.AdjustResize)]
public class QuickAdd : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        var look = Look.Load(this);
        SetTheme(look.Nerv ? Resource.Style.Nerv_Dialog : Resource.Style.Midnight_Dialog);
        base.OnCreate(savedInstanceState);
        var note = Intent?.HasExtra("note") == true;
        var scope = Intent?.GetStringExtra("scope") ?? "*";
        // As in the app: from "All" a new task goes to Editing.
        var group = scope == "*" ? GoogleGoalsSync.EditingGroup : scope;
        var list = TaskLists.Scopes.FirstOrDefault(s => s.Scope == group).Label ?? group;

        var column = Ui.Column(this);
        var pad = Ui.Dp(this, 16);
        column.SetPadding(pad, pad, pad, pad);
        column.Background = new Box(this, look.Panel, look.Edge, ticks: true);
        var title = Ui.Heading(this, note ? "Add to your notepad" : "New task in " + list, 17, Ui.Ink);
        title.SetPadding(0, 0, 0, Ui.Dp(this, 12));
        column.AddView(title);
        Window!.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(Android.Graphics.Color.Transparent));

        var box = new EditText(this) { Hint = note ? "What's on your mind?" : "What needs doing?", ImeOptions = ImeAction.Done };
        box.SetSingleLine(true);
        box.InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagCapSentences;
        Ui.Field(box);
        column.AddView(box, Ui.Wide(this, bottom: 10));

        var added = false;
        void Add()
        {
            var text = box.Text?.Trim();
            if (added || string.IsNullOrEmpty(text)) return;
            added = true;
            var data = PhoneData.Shared;
            if (note)
            {
                // A new line at the end. Sent with what was there, so only the addition lands on the PC.
                var pad = data.Pad.TrimEnd();
                data.Add(new PhoneChange { Kind = PhoneChange.Pad, Base = data.Pad, Text = pad.Length == 0 ? text : pad + "\n" + text });
            }
            else data.AddTask(new DailyGoal { Text = text, Group = group });
            HomeWidget.RefreshAll(this);
            TaskSync.Soon(this);
            Finish();
        }

        box.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Done) Add();
        };
        var button = Ui.Button(this, "Add", primary: true);
        button.Click += (_, _) => Add();
        column.AddView(button, Ui.Wide(this));

        SetContentView(column);
        Window!.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        box.RequestFocus();
    }
}
