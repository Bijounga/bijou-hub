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
    private readonly List<(string Name, LinearLayout View, ImageView Icon, TextView Label, int Drawable)> _tabs = new();
    private bool _resumed;
    private bool _arriving = true; // a screen just opened, so its bars fill from empty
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
        var look = Look.Load(this);
        SetTheme(look.Nerv ? Resource.Style.Nerv : Resource.Style.Midnight);
        base.OnCreate(savedInstanceState);
        Window!.SetBackgroundDrawable(new Backdrop(this));
        _data = PhoneData.Shared;
        _openId = savedInstanceState?.GetString(OpenKey);
        _tab = savedInstanceState?.GetString(TabKey) ?? "Videos";
        _scope = savedInstanceState?.GetString(ScopeKey) ?? "*";
        if (savedInstanceState == null) Asked(Intent);

        var root = Ui.Column(this);
        root.SetOnApplyWindowInsetsListener(new Insets(Ui.Dp(this, 16)));

        _update = Ui.Button(this, "", primary: true);
        _update.Visibility = ViewStates.Gone;
        _update.Click += async (_, _) => await InstallUpdate();
        root.AddView(_update, Inset(bottom: 8));

        _signIn = Ui.Button(this, "Sign in with Google", primary: true);
        _signIn.Visibility = ViewStates.Gone;
        _signIn.Click += async (_, _) => await Sync(ask: true);
        root.AddView(_signIn, Inset(bottom: 8));

        _scroll = new ScrollView(this);
        _content = Ui.Column(this);
        _content.SetPadding(Ui.Dp(this, Margin), 0, Ui.Dp(this, Margin), 0);
        _scroll.AddView(_content);
        // A thin, faint scrollbar, and rows fade out under the tab bar instead of being sliced.
        var thumb = new Android.Graphics.Drawables.GradientDrawable();
        thumb.SetColor(Android.Graphics.Color.Argb(70, Ui.Muted.R, Ui.Muted.G, Ui.Muted.B));
        thumb.SetCornerRadius(Ui.Dp(this, 2));
        thumb.SetSize(Ui.Dp(this, 3), Ui.Dp(this, 3));
        _scroll.ScrollBarSize = Ui.Dp(this, 3);
        _scroll.VerticalScrollbarThumbDrawable = thumb;
        _scroll.VerticalFadingEdgeEnabled = true;
        _scroll.SetFadingEdgeLength(Ui.Dp(this, 20));
        root.AddView(_scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        var bar = Ui.Row(this);
        Ui.Frame(bar);
        var inset = Ui.Dp(this, 4);
        bar.SetPadding(inset, inset, inset, inset);
        _tabs.Clear();
        foreach (var (name, drawable) in new[] { ("Videos", Resource.Drawable.ic_videos), ("Tasks", Resource.Drawable.ic_tasks), ("Notes", Resource.Drawable.ic_notes) })
        {
            var tab = Ui.Column(this);
            tab.SetGravity(GravityFlags.CenterHorizontal);
            tab.SetPadding(0, Ui.Dp(this, 8), 0, Ui.Dp(this, 6));
            var icon = Ui.IconView(this, drawable, Ui.Muted, 22);
            var label = Ui.Heading(this, name, 12, Ui.Muted);
            label.Gravity = GravityFlags.Center;
            tab.AddView(icon, Ui.Wide(this, bottom: 2));
            tab.AddView(label, Ui.Wide(this));
            tab.Clickable = true;
            tab.Click += (_, _) => SwitchTo(name);
            _tabs.Add((name, tab, icon, label, drawable));
            bar.AddView(tab, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        }
        _undo = UndoBar();
        root.AddView(_undo, root.IndexOfChild(_scroll) + 1, Inset(bottom: 8));
        root.AddView(bar, Inset());

        SetContentView(root);
        Redraw();
    }

    private const int Margin = 16; // dp, at the sides

    private LinearLayout.LayoutParams Inset(int bottom = 0)
    {
        var wide = Ui.Wide(this, bottom);
        wide.LeftMargin = wide.RightMargin = Ui.Dp(this, Margin);
        return wide;
    }

    protected override async void OnResume()
    {
        base.OnResume();
        ShowUndo(); // still there after turning the phone
        // A widget may have changed things, or just been added.
        if (_resumed && !(_tab == "Notes" && _drafts.ContainsKey("pad"))) Redraw();
        _resumed = true;
        await Sync(ask: false);
        await CheckForUpdate(told: false);
    }

    // A widget was tapped: show what it asked for.
    private void Asked(Intent? intent)
    {
        if (intent?.GetStringExtra("tab") is not { } tab) return;
        _tab = tab;
        _openId = intent.GetStringExtra("project");
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent?.HasExtra("tab") != true) return;
        if (_tab == "Notes") SavePad();
        HideKeyboard();
        _typingIn = null;
        _arriving = true;
        Asked(intent);
        Redraw();
        _scroll.ScrollTo(0, 0);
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
            HomeWidget.RefreshAll(this);
            // Not under someone in the notepad: only when there's something else to show, and nothing typed.
            // Not under a task being dragged either: letting go redraws.
            // And not at all if nothing differs from what's showing, so the page doesn't blink.
            if (!_dragging && Shown() != _drawn && (_tab != "Notes" || (!_drafts.ContainsKey("pad") && _data.Pad != _padSeen))) Redraw();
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
        HomeWidget.RefreshAll(this);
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
        _arriving = true;
        _openId = null;
        _typingIn = null;
        Redraw();
        _scroll.ScrollTo(0, 0);
    }

    private void Open(string? projectId)
    {
        HideKeyboard();
        _arriving = true;
        _openId = projectId;
        _typingIn = null;
        Redraw();
        _scroll.ScrollTo(0, 0);
    }

    // Everything a screen is built from, to tell whether it needs building again.
    private string Shown() => System.Text.Json.JsonSerializer.Serialize(
        new object?[] { _data.Projects, _data.Channels, _data.Tasks, _data.Pad, _data.Synced == null, DateTime.Today });

    private string _drawn = "";

    private void Redraw()
    {
        _drawn = Shown();
        _content.RemoveAllViews();
        foreach (var (name, view, icon, label, drawable) in _tabs)
        {
            var on = name == _tab;
            var color = on ? Ui.Accent : Ui.Muted;
            view.Selected = on;
            view.Background = Ui.Pressable(on ? new Box(this, Look.Now.SelectedFill, Look.Now.SelectedEdge, ticks: true) : null, this);
            icon.ImageTintList = Android.Content.Res.ColorStateList.ValueOf(color);
            label.SetTextColor(color);
        }

        if (_tab == "Tasks") ShowTasks();
        else if (_tab == "Notes") ShowNotes();
        else if (_data.Projects.FirstOrDefault(p => p.Id == _openId) is { } project) ShowProject(project);
        else ShowVideos();

        _statusLine = Ui.Text(this, Status(), 11, Ui.Muted);
        _statusLine.Gravity = GravityFlags.Center;
        _statusLine.SetPadding(0, Ui.Dp(this, 20), 0, Ui.Dp(this, 8));
        _content.AddView(_statusLine, Ui.Wide(this));
        _arriving = false;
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
            view.SetPadding(bars.Left, bars.Top + pad, bars.Right, bars.Bottom + pad / 2);
            return insets;
        }
    }
}
