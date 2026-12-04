using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using BijouHub.Models;

namespace BijouHub.Droid;

// One screen at a time: the list of videos, or one video's goals and notes. "Add an idea" is at the
// bottom of both.
[Activity(Label = "BijouHub", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
    WindowSoftInputMode = SoftInput.AdjustResize)]
public class MainActivity : Activity
{
    private const string OpenKey = "open";

    private PhoneData _data = null!;
    private LinearLayout _content = null!;
    private Button _update = null!;
    private string? _openId;
    private Updater.Release? _release;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _data = new PhoneData();
        _openId = savedInstanceState?.GetString(OpenKey);

        var root = Ui.Column(this);
        root.SetBackgroundColor(Ui.Back);
        root.SetOnApplyWindowInsetsListener(new Insets(Ui.Dp(this, 16)));

        _update = Ui.Button(this, "", primary: true);
        _update.Visibility = ViewStates.Gone;
        _update.Click += async (_, _) => await InstallUpdate();
        root.AddView(_update, Ui.Wide(this, bottom: 8));

        var scroll = new ScrollView(this);
        _content = Ui.Column(this);
        scroll.AddView(_content);
        root.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        var idea = Ui.Button(this, "+  Add an idea", primary: true);
        idea.Click += (_, _) => Capture();
        root.AddView(idea, Ui.Wide(this));

        SetContentView(root);
        Show();
    }

    protected override async void OnResume()
    {
        base.OnResume();
        _release = await Updater.CheckAsync(this);
        if (_release == null) return;
        _update.Text = $"Update to {_release.Version}";
        _update.Visibility = ViewStates.Visible;
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        outState.PutString(OpenKey, _openId);
        base.OnSaveInstanceState(outState);
    }

#pragma warning disable CS0672, CA1422 // the manifest keeps the classic back button
    public override void OnBackPressed()
    {
        if (_openId == null) base.OnBackPressed();
        else
        {
            _openId = null;
            Show();
        }
    }
#pragma warning restore CS0672, CA1422

    private Project? Open => _data.Projects.FirstOrDefault(p => p.Id == _openId);

    private void Show()
    {
        _content.RemoveAllViews();
        if (Open is { } project) ShowProject(project);
        else ShowList();
    }

    private void ShowList()
    {
        _content.AddView(Ui.Text(this, "Videos", 28, Ui.Ink, bold: true));
        _content.AddView(Ui.Label(this, $"SAMPLE DATA · GOOGLE DRIVE NOT CONNECTED YET · v{Updater.Current(this)}"));

        foreach (var project in _data.Projects)
        {
            var card = Ui.CardBox(this);
            card.AddView(Ui.Text(this, project.Name, 18, Ui.Ink, bold: true));
            card.AddView(Ui.Text(this, $"{project.CompletionPercentText} complete", 13, Ui.Muted));
            card.AddView(Ui.Progress(this, project.Completion));
            if (project.NextIncompleteGoal() is { } next)
                card.AddView(Ui.Text(this, $"Up next: {next.Name}", 15, Ui.Accent));
            card.Clickable = true;
            card.Click += (_, _) =>
            {
                _openId = project.Id;
                Show();
            };
            _content.AddView(card);
        }
    }

    private void ShowProject(Project project)
    {
        var back = Ui.Text(this, "‹  Videos", 16, Ui.Accent);
        back.SetPadding(0, Ui.Dp(this, 8), 0, Ui.Dp(this, 12));
        back.Click += (_, _) =>
        {
            _openId = null;
            Show();
        };
        _content.AddView(back);
        _content.AddView(Ui.Text(this, project.Name, 24, Ui.Ink, bold: true));
        _content.AddView(Ui.Text(this, $"{project.CompletionPercentText} complete", 14, Ui.Muted));
        _content.AddView(Ui.Progress(this, project.Completion));

        _content.AddView(Ui.Label(this, "GOALS"));
        foreach (var goal in project.Goals) AddGoalRow(goal, 0);

        _content.AddView(Ui.Label(this, "NOTES"));
        if (project.Notes.Count == 0) _content.AddView(Ui.Text(this, "No notes yet.", 14, Ui.Muted));
        foreach (var note in project.Notes.OrderByDescending(n => n.Timestamp))
        {
            var card = Ui.CardBox(this);
            card.AddView(Ui.Text(this, note.Text, 15, Ui.Ink));
            card.AddView(Ui.Text(this, note.Timestamp.ToString("MMM d, h:mm tt"), 12, Ui.Muted));
            _content.AddView(card);
        }
    }

    // A goal with sub-goals is a heading; its progress comes from them.
    private void AddGoalRow(Goal goal, int depth)
    {
        View row;
        if (goal.SubGoals.Count > 0)
            row = Ui.Text(this, goal.Name, 16, Ui.Ink, bold: true);
        else
        {
            var box = new CheckBox(this) { Text = goal.Name, TextSize = 16, Checked = goal.IsComplete };
            box.SetTextColor(Ui.Ink);
            box.SetMinHeight(Ui.Dp(this, 48));
            box.CheckedChange += (_, e) =>
            {
                goal.IsComplete = e.IsChecked;
                _data.Save();
                box.Post(Show);
            };
            row = box;
        }
        row.SetPadding(row.PaddingLeft, Ui.Dp(this, 6), 0, Ui.Dp(this, 6));
        _content.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, depth * 24)
        });
        foreach (var sub in goal.SubGoals) AddGoalRow(sub, depth + 1);
    }

    // Type it, say which video, and whether it's a note or a goal.
    private void Capture()
    {
        if (_data.Projects.Count == 0) return;

        var box = Ui.Column(this);
        var pad = Ui.Dp(this, 20);
        box.SetPadding(pad, pad / 2, pad, 0);

        var text = new EditText(this) { Hint = "What's the idea?" };
        box.AddView(text);

        var videos = new Spinner(this)
        {
            Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerDropDownItem,
                _data.Projects.Select(p => p.Name).ToArray())
        };
        videos.SetSelection(Math.Max(0, _data.Projects.FindIndex(p => p.Id == _openId)));
        box.AddView(videos);

        var asGoal = new CheckBox(this) { Text = "Add as a goal (otherwise a note)" };
        box.AddView(asGoal);

        var dialog = new AlertDialog.Builder(this, Android.Resource.Style.ThemeDeviceDefaultDialogAlert)
            .SetTitle("Add an idea")!
            .SetView(box)!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .SetPositiveButton("Add", (_, _) =>
            {
                var idea = text.Text?.Trim();
                if (string.IsNullOrEmpty(idea)) return;
                var project = _data.Projects[videos.SelectedItemPosition];
                if (asGoal.Checked) _data.AddGoal(project, idea);
                else _data.AddNote(project, idea);
                Toast.MakeText(this, $"Added to {project.Name}", ToastLength.Short)!.Show();
                Show();
            })!
            .Create()!;
        dialog.Window!.SetSoftInputMode(SoftInput.StateVisible);
        dialog.Show();
        text.RequestFocus();
    }

    private async Task InstallUpdate()
    {
        if (_release == null) return;
        if (!PackageManager!.CanRequestPackageInstalls())
        {
            // The first time, Android wants BijouHub allowed to install apps.
            Toast.MakeText(this, "Allow BijouHub to install apps, then tap Update again", ToastLength.Long)!.Show();
            StartActivity(new Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
                Android.Net.Uri.Parse("package:" + PackageName)));
            return;
        }

        _update.Enabled = false;
        _update.Text = "Downloading…";
        try
        {
            await Updater.InstallAsync(this, _release);
        }
        catch (Exception)
        {
            Toast.MakeText(this, "The update didn't download. Try again.", ToastLength.Long)!.Show();
        }
        _update.Enabled = true;
        _update.Text = $"Update to {_release.Version}";
    }

    // Android draws apps edge to edge now: keep clear of the status bar, the camera and the keyboard.
    private sealed class Insets(int pad) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View view, WindowInsets insets)
        {
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            view.SetPadding(bars.Left + pad, bars.Top + pad, bars.Right + pad, bars.Bottom + pad / 2);
            return insets;
        }
    }
}
