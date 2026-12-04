using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Droid;

// One screen at a time, with Videos, Tasks and Notes tabs at the bottom. The screens are in Screens.cs.
[Activity(Label = "BijouHub", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
    WindowSoftInputMode = SoftInput.AdjustResize)]
public partial class MainActivity : Activity
{
    private const string OpenKey = "open";
    private const string TabKey = "tab";
    private const string ScopeKey = "scope";

    private string _tab = "Videos";
    private readonly List<Button> _tabs = new();
    private ScrollView _scroll = null!;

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
        _data = PhoneData.Shared;
        _openId = savedInstanceState?.GetString(OpenKey);
        _tab = savedInstanceState?.GetString(TabKey) ?? "Videos";
        _scope = savedInstanceState?.GetString(ScopeKey) ?? "*";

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

        _scroll = new ScrollView(this);
        _content = Ui.Column(this);
        _scroll.AddView(_content);
        root.AddView(_scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var name in new[] { "Videos", "Tasks", "Notes" })
        {
            var button = Ui.Button(this, name);
            button.Click += (_, _) => SwitchTo(name);
            _tabs.Add(button);
            bar.AddView(button, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { LeftMargin = Ui.Dp(this, 3), RightMargin = Ui.Dp(this, 3) });
        }
        _undo = UndoBar();
        root.AddView(_undo, root.IndexOfChild(_scroll) + 1, Ui.Wide(this, bottom: 8));
        root.AddView(bar, Ui.Wide(this));

        SetContentView(root);
        Redraw();
    }

    protected override async void OnResume()
    {
        base.OnResume();
        ShowUndo(); // still there after turning the phone
        // The widget may have changed things, or just been added.
        if (_tab == "Tasks") Redraw();
        await Sync(ask: false);
        await CheckForUpdate(told: false);
    }

    // `told`: the user tapped the check icon, so they get an answer either way.
    private async Task CheckForUpdate(bool told)
    {
        if (told) Toast.MakeText(this, "Checking for updates…", ToastLength.Short)!.Show();
        try
        {
            _release = await Updater.CheckAsync(this);
        }
        catch (Exception e)
        {
            Android.Util.Log.Warn("BijouHub", e.ToString());
            if (told) Toast.MakeText(this, "Couldn't check. Are you online?", ToastLength.Long)!.Show();
            return;
        }
        if (_release != null)
        {
            _update.Text = $"Update to {_release.Version}";
            _update.Visibility = ViewStates.Visible;
        }
        if (told)
            Toast.MakeText(this, _release == null ? $"You're up to date (v{Updater.Current(this)})" : $"{_release.Version} is ready: tap Update at the top",
                ToastLength.Long)!.Show();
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
        SetStatus("Syncing…");
        try
        {
            await _data.SyncAsync(new Drive(_token!, "BijouHub"), _token!);
            SetStatus("");
            TaskWidget.Refresh(this);
            // Not under someone in the notepad: only when there's something else to show, and nothing typed.
            // Not under a task being dragged either: letting go redraws.
            if (!_dragging && (_tab != "Notes" || (!_drafts.ContainsKey("pad") && _data.Pad != _padSeen))) Redraw();
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    // The status line changes on its own; the screen under it is only redrawn when there's something new.
    private void SetStatus(string status)
    {
        _status = status;
        if (_statusLine != null) _statusLine.Text = Status();
    }

    private void Fail(Exception e)
    {
        Android.Util.Log.Warn("BijouHub", e.ToString());
        SetStatus(e is HttpRequestException { StatusCode: null } or TaskCanceledException ? "Offline. Your changes will send later." : "Couldn't sync: " + e.Message);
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
    private async void Change(PhoneChange change, bool redraw = true)
    {
        _data.Add(change);
        if (redraw) Redraw();
        if (_token != null) await Sync(ask: false);
    }

    protected override void OnPause()
    {
        SavePad();
        // Leaving the app settles a delete; turning the phone doesn't, so Undo survives that.
        if (!IsChangingConfigurations) CommitDelete();
        // The home screen is about to show: bring the widget up to date, and send anything still waiting.
        TaskWidget.Refresh(this);
        if (_data.Waiting > 0) TaskSync.Soon(this);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _undo.RemoveCallbacks(CommitDelete);
        base.OnDestroy();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        outState.PutString(OpenKey, _openId);
        outState.PutString(TabKey, _tab);
        outState.PutString(ScopeKey, _scope);
        base.OnSaveInstanceState(outState);
    }

#pragma warning disable CS0672, CA1422 // the manifest keeps the classic back button
    public override void OnBackPressed()
    {
        if (_openId != null) Open(null);
        else if (_tab != "Videos") SwitchTo("Videos");
        else base.OnBackPressed();
    }
#pragma warning restore CS0672, CA1422

    private TextView? _statusLine;

    private void SwitchTo(string tab)
    {
        if (_tab == "Notes") SavePad();
        HideKeyboard();
        _tab = tab;
        _openId = null;
        _typingIn = null;
        Redraw();
        _scroll.ScrollTo(0, 0);
    }

    private void Open(string? projectId)
    {
        HideKeyboard();
        _openId = projectId;
        _typingIn = null;
        Redraw();
        _scroll.ScrollTo(0, 0);
    }

    private void Redraw()
    {
        _content.RemoveAllViews();
        for (var i = 0; i < _tabs.Count; i++)
        {
            var on = _tabs[i].Text == _tab;
            _tabs[i].SetTextColor(on ? Ui.Accent : Ui.Muted);
        }

        if (_tab == "Tasks") ShowTasks();
        else if (_tab == "Notes") ShowNotes();
        else if (_data.Projects.FirstOrDefault(p => p.Id == _openId) is { } project) ShowProject(project);
        else ShowVideos();

        _statusLine = Ui.Text(this, Status(), 12, Ui.Muted);
        _statusLine.SetPadding(0, Ui.Dp(this, 20), 0, Ui.Dp(this, 8));
        _content.AddView(_statusLine);
    }

    private string Status()
    {
        var state = _status.Length > 0 ? _status
            : _data.Synced is { } when ? $"Synced {when:MMM d, h:mm tt}" : "Not connected";
        if (_data.Waiting > 0) state += $" · {_data.Waiting} waiting to send";
        return $"{state} · v{Updater.Current(this)}";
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
