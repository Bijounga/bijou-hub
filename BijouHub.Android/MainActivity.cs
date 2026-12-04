using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using BijouHub.Models;
using BijouHub.Services;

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
    private string? _token;
    private string _status = "";
    private Button _signIn = null!;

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

        _signIn = Ui.Button(this, "Sign in with Google", primary: true);
        _signIn.Visibility = ViewStates.Gone;
        _signIn.Click += async (_, _) => await Sync(ask: true);
        root.AddView(_signIn, Ui.Wide(this, bottom: 8));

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
        await Sync(ask: false);
        _release = await Updater.CheckAsync(this);
        if (_release == null) return;
        _update.Text = $"Update to {_release.Version}";
        _update.Visibility = ViewStates.Visible;
    }

    // Asked only when the button is tapped; otherwise it syncs quietly if Google already said yes.
    private async Task Sync(bool ask)
    {
        try
        {
            _token = await SignIn.TokenAsync(this, ask);
            _signIn.Visibility = _token == null ? ViewStates.Visible : ViewStates.Gone;
            if (_token != null) await Pull();
        }
        catch (Exception e)
        {
            _signIn.Visibility = _data.Synced == null ? ViewStates.Visible : ViewStates.Gone;
            Fail(e);
        }
    }

    private async Task Pull()
    {
        _status = "Syncing…";
        Show();
        try
        {
            await _data.SyncAsync(new Drive(_token!, "BijouHub"));
            _status = "";
            Show();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private void Fail(Exception e)
    {
        Android.Util.Log.Warn("BijouHub", e.ToString());
        _status = e is HttpRequestException { StatusCode: null } or TaskCanceledException ? "Offline. Your changes will send later." : "Couldn't sync: " + e.Message;
        Show();
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != SignIn.RequestCode) return;
        try
        {
            _token = SignIn.TokenFrom(this, data);
            if (_token == null) return;
            _signIn.Visibility = ViewStates.Gone;
            await Pull();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    // Saved on the phone at once, then sent.
    private async void Change(PhoneChange change)
    {
        _data.Add(change);
        Show();
        if (_token != null) await Sync(ask: false);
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
        _content.AddView(Ui.Label(this, Status()));
        if (_data.Projects.Count == 0)
            _content.AddView(Ui.Text(this, _data.Synced == null ? "Sign in to see your videos." : "No projects yet.", 15, Ui.Muted));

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

    private string Status()
    {
        var state = _status.Length > 0 ? _status
            : _data.Synced is { } when ? $"Synced {when:MMM d, h:mm tt}" : "Not connected";
        if (_data.Waiting > 0) state += $" · {_data.Waiting} waiting to send";
        return $"{state} · v{Updater.Current(this)}";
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
                var change = new PhoneChange { Kind = PhoneChange.Tick, ProjectId = _openId!, GoalId = goal.Id, Done = e.IsChecked };
                box.Post(() => Change(change));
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
        var projects = _data.Projects.ToList(); // a sync may swap the list while the box is open

        var box = Ui.Column(this);
        var pad = Ui.Dp(this, 20);
        box.SetPadding(pad, pad / 2, pad, 0);

        var text = new EditText(this) { Hint = "What's the idea?" };
        box.AddView(text);

        var videos = new Spinner(this)
        {
            Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerDropDownItem,
                projects.Select(p => p.Name).ToArray())
        };
        videos.SetSelection(Math.Max(0, projects.FindIndex(p => p.Id == _openId)));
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
                var project = projects[videos.SelectedItemPosition];
                Toast.MakeText(this, $"Added to {project.Name}", ToastLength.Short)!.Show();
                Change(new PhoneChange { Kind = asGoal.Checked ? PhoneChange.NewGoal : PhoneChange.Note, ProjectId = project.Id, Text = idea });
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
