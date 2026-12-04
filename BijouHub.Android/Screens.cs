using Android.Graphics;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Services.GoogleTasks;

namespace BijouHub.Droid;

// The three tabs (videos, tasks, notes) and a video's own page.
public partial class MainActivity
{
    private string _scope = "*";

    // What's half typed in each box, so a redraw (a sync finishing) or turning the phone never loses it.
    private static readonly Dictionary<string, string> _drafts = new();
    private string? _typingIn;

    // ---------- Videos ----------

    private void ShowVideos()
    {
        Title("Videos");
        if (_data.Projects.Count == 0)
            _content.AddView(Ui.Text(this, _data.Synced == null ? "Sign in to see your videos." : "No projects yet.", 15, Ui.Muted));

        var channels = _data.Channels.Select(c => (Id: (string?)c.Id, c.Name)).Append((null, "No channel")).ToList();
        foreach (var (id, name) in channels)
        {
            var projects = _data.Projects
                .Where(p => id == null ? _data.Channels.All(c => c.Id != p.ChannelId) : p.ChannelId == id)
                .OrderByDescending(p => p.IsMain).ThenByDescending(p => p.Completion).ToList();
            if (projects.Count == 0) continue;
            if (_data.Channels.Count > 0) _content.AddView(Ui.Label(this, name.ToUpperInvariant()));
            foreach (var project in projects) _content.AddView(VideoRow(project));
        }
        OfferWidget(typeof(VideoWidget), "Put videos on your home screen");
    }

    // The ones being worked on get a card with their progress; the rest are one quiet line.
    private View VideoRow(Project project)
    {
        var card = Ui.CardBox(this);
        var started = project.IsMain || project.Completion > 0;
        var top = Ui.Row(this);
        if (project.IsMain)
            top.AddView(Ui.IconView(this, Resource.Drawable.ic_star, Look.Now.Hazard, 16, "Main video"),
                new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)));
        var name = started ? Ui.Text(this, project.Name, 17, Ui.Ink, bold: true) : Ui.Text(this, project.Name, 15, Ui.Muted);
        top.AddView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        if (started)
        {
            var percent = Ui.Heading(this, project.CompletionPercentText, 22, Ui.Accent);
            percent.SetPadding(Ui.Dp(this, 12), 0, 0, 0);
            top.AddView(percent);
        }
        else
        {
            top.AddView(Ui.IconView(this, Resource.Drawable.ic_chevron_right, Ui.Muted, 16));
            card.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 12), Ui.Dp(this, 12), Ui.Dp(this, 12));
            card.LayoutParameters = Ui.Wide(this, bottom: 8);
        }
        card.AddView(top, Ui.Wide(this));
        if (started)
        {
            card.AddView(new ProgressLine(this, project.Completion, _arriving), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 12)
            });
            if (project.NextIncompleteGoal() is { } next)
            {
                var line = Ui.Text(this, "Next: " + next.Name, 13, Ui.Muted);
                line.SetPadding(0, Ui.Dp(this, 10), 0, 0);
                card.AddView(line);
            }
        }
        card.Clickable = true;
        card.Foreground = Ui.Pressable(card.Foreground, this);
        card.Click += (_, _) => Open(project.Id);
        return card;
    }

    private void ShowProject(Project project)
    {
        var back = Ui.IconText(this, Resource.Drawable.ic_back, "Videos", 15, Ui.Accent);
        back.Click += (_, _) => Open(null);
        _content.AddView(back, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

        var head = Ui.CardBox(this);
        head.AddView(Ui.Heading(this, project.Name, 22, Ui.Ink));
        var done = Ui.Text(this, $"{project.CompletionPercentText} complete", 13, Ui.Muted);
        done.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 10));
        head.AddView(done);
        head.AddView(new ProgressLine(this, project.Completion, _arriving), Ui.Wide(this));
        _content.AddView(head);

        _content.AddView(Ui.Label(this, "GOALS"));
        if (project.Goals.Count > 0)
        {
            var goals = Ui.CardBox(this);
            goals.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 6), Ui.Dp(this, 8), Ui.Dp(this, 6));
            foreach (var goal in project.Goals) AddGoalRow(goals, project, goal, 0);
            _content.AddView(goals);
        }
        AddBox("goal:" + project.Id, "Add a goal", text =>
            Change(new PhoneChange { Kind = PhoneChange.NewGoal, ProjectId = project.Id, Text = text }));

        _content.AddView(Ui.Label(this, "TASKS"));
        foreach (var task in OpenTasks().Where(t => t.ProjectId == project.Id)) _content.AddView(TaskCard(Swipeable(task, showProject: false)), Ui.Wide(this, bottom: 8));
        AddBox("task:" + project.Id, "Add a task for this video", text =>
            NewTask(new DailyGoal { Text = text, Group = GoogleGoalsSync.EditingGroup, ProjectId = project.Id, ProjectName = project.Name }));

        _content.AddView(Ui.Label(this, "MY NOTES"));
        if (!string.IsNullOrWhiteSpace(project.NotesPlainText))
        {
            var card = Ui.CardBox(this);
            card.AddView(Ui.Text(this, project.NotesPlainText.Trim(), 14, Ui.Ink));
            _content.AddView(card);
        }
        AddBox("note:" + project.Id, "Add a note", text =>
            Change(new PhoneChange { Kind = PhoneChange.Note, ProjectId = project.Id, Text = text }));
    }

    // A goal with sub-goals is a heading; its progress comes from them.
    private void AddGoalRow(LinearLayout into, Project project, Goal goal, int depth)
    {
        View row;
        if (goal.SubGoals.Count > 0)
        {
            row = Ui.Text(this, goal.Name, 15, Ui.Ink, bold: true);
            row.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 10), 0, Ui.Dp(this, 4));
        }
        else
        {
            row = Check(goal.Name, goal.IsComplete, done =>
                Change(new PhoneChange { Kind = PhoneChange.Tick, ProjectId = project.Id, GoalId = goal.Id, Done = done }));
        }
        into.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, depth * 24)
        });
        foreach (var sub in goal.SubGoals) AddGoalRow(into, project, sub, depth + 1);
    }

    // ---------- Tasks ----------

    private IEnumerable<DailyGoal> OpenTasks() => _data.Open("*").Where(t => t.StableKey != _deleting?.StableKey);

    private void ShowTasks()
    {
        Title("Tasks");
        var open = OpenTasks().ToList();

        var chips = new LinearLayout(this) { Orientation = Orientation.Horizontal, BaselineAligned = false };
        foreach (var (scope, label) in TaskLists.Scopes)
        {
            var count = open.Count(t => scope == "*" || GoogleGoalsSync.GroupOf(t) == scope);
            var chip = Ui.Chip(this, $"{label} {count}", scope == _scope);
            chip.Click += (_, _) =>
            {
                _scope = scope;
                Redraw();
            };
            // Longer names get more of the row; the text shrinks if it must.
            chip.SetPadding(Ui.Dp(this, 3), 0, Ui.Dp(this, 3), 0);
            chip.SetMaxLines(1);
            chip.SetAutoSizeTextTypeUniformWithConfiguration(9, Look.Now.Nerv ? 15 : 14, 1, (int)Android.Util.ComplexUnitType.Sp);
            chips.AddView(chip, new LinearLayout.LayoutParams(0, Ui.Dp(this, 42), label.Length + 5)
            {
                LeftMargin = scope == "*" ? 0 : Ui.Dp(this, 6)
            });
        }
        _content.AddView(chips, Ui.Wide(this, bottom: 12));

        var group = _scope == "*" ? GoogleGoalsSync.EditingGroup : _scope;
        AddBox("task:" + _scope, "Add a task", text => NewTask(new DailyGoal { Text = text, Group = group }));

        var shown = open.Where(t => _scope == "*" || GoogleGoalsSync.GroupOf(t) == _scope).ToList();
        if (shown.Count == 0)
        {
            var none = Ui.Text(this, "Nothing left here.", 14, Ui.Muted);
            none.Gravity = GravityFlags.Center;
            none.SetPadding(0, Ui.Dp(this, 24), 0, Ui.Dp(this, 16));
            _content.AddView(none, Ui.Wide(this));
        }
        var list = Ui.Column(this);
        foreach (var task in shown) list.AddView(DragRow(list, task), Ui.Wide(this, bottom: RowGap));
        _content.AddView(list, Ui.Wide(this));
        ShowCompletedToday();
        OfferWidget(typeof(TaskWidget), "Put tasks on your home screen");
    }

    // Until its widget is there, one quiet line to put it on the home screen.
    private void OfferWidget(Type widget, string says)
    {
        if (HomeWidget.IsOnHomeScreen(this, widget)) return;
        var offer = Ui.IconText(this, Resource.Drawable.ic_add, says, 14, Ui.Accent);
        offer.Click += (_, _) =>
        {
            if (!HomeWidget.Pin(this, widget))
                Toast.MakeText(this, "Long-press your home screen, tap Widgets, then BijouHub", ToastLength.Long)!.Show();
        };
        _content.AddView(offer, Ui.Wide(this));
    }

    private static bool _showCompleted;

    // What was ticked off today, folded away. Unticking brings a task back.
    private void ShowCompletedToday()
    {
        var done = _data.DoneToday(_scope).ToList();
        if (done.Count == 0) return;

        var toggle = Ui.IconText(this, _showCompleted ? Resource.Drawable.ic_chevron_down : Resource.Drawable.ic_chevron_right,
            $"Completed today  {done.Count}", 14, Ui.Muted);
        toggle.Click += (_, _) =>
        {
            _showCompleted = !_showCompleted;
            Redraw();
        };
        _content.AddView(toggle, Ui.Wide(this));
        if (!_showCompleted) return;

        foreach (var task in done)
        {
            var row = TaskCard(TaskRow(task, showProject: true));
            row.Alpha = 0.65f;
            _content.AddView(row, Ui.Wide(this, bottom: RowGap));
        }
    }

    private bool _dragging;

    // Slide a task left to delete it, right to star it (or unstar it).
    private View Swipeable(DailyGoal task, bool showProject) =>
        new SwipeRow(this, TaskRow(task, showProject), task.Starred ? "Unstar" : "Star",
            held => _dragging = held,
            left: () => AskDelete(task),
            right: () =>
            {
                _data.StarTask(task, !task.Starred);
                Redraw();
                _ = Sync(ask: false);
            });

    // ---------- Delete, with a few seconds to take it back ----------

    private const int UndoMillis = 6000;

    // Hidden but not yet deleted. Kept apart from the screen, which is rebuilt when the phone turns.
    private static DailyGoal? _deleting;

    private LinearLayout _undo = null!;
    private TextView _undoText = null!;

    private LinearLayout UndoBar()
    {
        var bar = Ui.CardBox(this);
        bar.Orientation = Orientation.Horizontal;
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 4));
        bar.Visibility = ViewStates.Gone;

        _undoText = Ui.Text(this, "", 15, Ui.Ink);
        _undoText.SetSingleLine(true);
        _undoText.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        bar.AddView(_undoText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { Gravity = GravityFlags.CenterVertical });

        var undo = Ui.Chip(this, "Undo", on: true);
        undo.Click += (_, _) =>
        {
            _deleting = null;
            ShowUndo();
            Redraw();
        };
        bar.AddView(undo);
        return bar;
    }

    private void AskDelete(DailyGoal task)
    {
        CommitDelete(); // one waiting at a time
        _deleting = task;
        ShowUndo();
        Redraw();
    }

    private void ShowUndo()
    {
        _undo.RemoveCallbacks(CommitDelete);
        _undo.Visibility = _deleting == null ? ViewStates.Gone : ViewStates.Visible;
        if (_deleting == null) return;
        _undoText.Text = "Deleted “" + _deleting.Text + "”";
        _undo.PostDelayed(CommitDelete, UndoMillis);
    }

    private void CommitDelete()
    {
        if (_deleting is not { } task) return;
        _deleting = null;
        _data.DeleteTask(task);
        ShowUndo();
        _ = Sync(ask: false);
    }

    // A task with a handle on the right: hold it and slide up or down to move the task.
    private View DragRow(LinearLayout list, DailyGoal task)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Tag = task.StableKey };
        Ui.Frame(row, ticks: task.Starred); // opaque, so it covers the others while it's held
        row.AddView(Swipeable(task, showProject: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        var handle = Ui.IconView(this, Resource.Drawable.ic_drag, Ui.Muted, 18, "Move " + task.Text);
        row.AddView(handle, new LinearLayout.LayoutParams(Ui.Dp(this, 48), ViewGroup.LayoutParams.MatchParent));

        float start = 0;
        handle.Touch += (_, e) =>
        {
            e.Handled = true;
            var y = e.Event!.RawY;
            switch (e.Event.Action)
            {
                case MotionEventActions.Down:
                    _dragging = true;
                    start = y;
                    handle.Parent!.RequestDisallowInterceptTouchEvent(true); // the page mustn't scroll instead
                    row.TranslationZ = Ui.Dp(this, 4);
                    break;
                case MotionEventActions.Move:
                    // Near an edge the page scrolls along, and the row stays under the finger.
                    var screen = new int[2];
                    _scroll.GetLocationOnScreen(screen);
                    var edge = Ui.Dp(this, 56);
                    var step = y < screen[1] + edge ? -Ui.Dp(this, 8) : y > screen[1] + _scroll.Height - edge ? Ui.Dp(this, 8) : 0;
                    if (step != 0)
                    {
                        var before = _scroll.ScrollY;
                        _scroll.ScrollBy(0, step);
                        start -= _scroll.ScrollY - before;
                    }
                    // Past the middle of a neighbour: they swap. The neighbour is the one re-added, since
                    // taking the held row out would drop the touch.
                    var at = list.IndexOfChild(row);
                    var moved = y - start;
                    if (moved > 0 && at < list.ChildCount - 1 && list.GetChildAt(at + 1) is { } below && moved > below.Height / 2f)
                    {
                        list.RemoveView(below);
                        list.AddView(below, at);
                        start += below.Height + Ui.Dp(this, RowGap);
                    }
                    else if (moved < 0 && at > 0 && list.GetChildAt(at - 1) is { } above && -moved > above.Height / 2f)
                    {
                        list.RemoveView(above);
                        list.AddView(above, at);
                        start -= above.Height + Ui.Dp(this, RowGap);
                    }
                    row.TranslationY = y - start;
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    _dragging = false;
                    row.TranslationY = 0;
                    row.TranslationZ = 0;
                    var keys = Enumerable.Range(0, list.ChildCount).Select(i => list.GetChildAt(i)!.Tag!.ToString()).ToList();
                    // After this touch is over: rebuilding the screen from inside it crashes Android.
                    _content.Post(() =>
                    {
                        var was = OpenTasks().Select(t => t.StableKey).Where(keys.Contains);
                        if (!keys.SequenceEqual(was))
                        {
                            _data.Reorder(keys);
                            _ = Sync(ask: false);
                        }
                        Redraw(); // starred ones go back above the rest
                    });
                    break;
            }
        };
        return row;
    }

    private const int RowGap = 8; // dp, between task cards

    private View TaskCard(View inside)
    {
        var card = Ui.Column(this);
        Ui.Frame(card, ticks: false);
        card.AddView(inside, Ui.Wide(this));
        return card;
    }

    private View TaskRow(DailyGoal task, bool showProject)
    {
        var column = Ui.Column(this);
        column.SetPadding(Ui.Dp(this, 6), Ui.Dp(this, 4), Ui.Dp(this, 6), Ui.Dp(this, 4));
        var check = Check(task.Text, task.Done, done =>
        {
            _data.TickTask(task, done);
            Redraw();
            _ = Sync(ask: false);
        });
        if (task.Done)
        {
            check.PaintFlags |= PaintFlags.StrikeThruText;
            check.SetTextColor(Ui.Muted);
        }
        var top = Ui.Row(this);
        top.AddView(check, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        if (task.Starred)
            top.AddView(Ui.IconView(this, Resource.Drawable.ic_star, Look.Now.Hazard, 16, "Starred"),
                new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)));
        column.AddView(top, Ui.Wide(this));
        var under = string.Join("  ·  ", new[]
        {
            DateTime.TryParse(task.Due, out var due) ? due.ToString("MMM d") : null,
            showProject ? task.ProjectName : null
        }.Where(s => !string.IsNullOrEmpty(s)));
        if (under.Length > 0)
        {
            var line = Ui.Text(this, under, 12, Ui.Muted);
            line.SetPadding(Ui.Dp(this, 40), 0, 0, Ui.Dp(this, 6));
            column.AddView(line);
        }
        return column;
    }

    private void NewTask(DailyGoal task)
    {
        _data.AddTask(task);
        Redraw();
        _ = Sync(ask: false);
    }

    // ---------- Notes: the PC's notepad ----------

    private EditText? _pad;
    private string _padSeen = "";

    private void ShowNotes()
    {
        Title("Notes");
        _padSeen = _data.Pad;
        _pad = new EditText(this)
        {
            Hint = "Your notepad, the same one as on your PC",
            Gravity = GravityFlags.Top | GravityFlags.Start,
            InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagMultiLine | Android.Text.InputTypes.TextFlagCapSentences
        };
        Ui.Field(_pad);
        _pad.SetLineSpacing(Ui.Dp(this, 4), 1);
        _pad.SetMinLines(12);
        _pad.Text = _drafts.GetValueOrDefault("pad") ?? _padSeen;
        _pad.TextChanged += (_, _) => _drafts["pad"] = _pad.Text ?? "";
        _content.AddView(_pad, Ui.Wide(this, bottom: 10));

        var save = Ui.Button(this, "Save", primary: true);
        save.Click += (_, _) =>
        {
            HideKeyboard();
            SavePad();
            Redraw();
        };
        _content.AddView(save, Ui.Wide(this));
        OfferWidget(typeof(NoteWidget), "Put the notepad on your home screen");
    }

    // Also on leaving the tab or the app, so nothing typed is lost.
    private void SavePad()
    {
        if (!_drafts.Remove("pad", out var text) || text.TrimEnd() == _padSeen.TrimEnd()) return;
        Change(new PhoneChange { Kind = PhoneChange.Pad, Base = _padSeen, Text = text }, redraw: false);
        _padSeen = text;
    }

    // ---------- Pieces ----------

    // The tab's name, with the look switch and the check-for-updates icon at the far end.
    private void Title(string text)
    {
        var row = Ui.Row(this);
        row.AddView(Ui.Heading(this, text, 28, Ui.Ink), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));

        var theme = Ui.IconButton(this, Resource.Drawable.ic_theme, Look.Now.Nerv ? "Switch to Midnight" : "Switch to NERV", Ui.Muted);
        theme.Click += (_, _) =>
        {
            Look.Switch(this);
            HomeWidget.RefreshAll(this);
            Recreate(); // keeps the tab, what's half typed and a waiting Undo, like turning the phone
        };
        var check = Ui.IconButton(this, Resource.Drawable.ic_refresh, "Check for updates", Ui.Muted);
        check.Click += async (_, _) =>
        {
            _ = Sync(ask: false);
            await CheckForUpdate(told: true);
        };
        foreach (var icon in new[] { theme, check })
            row.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)));
        var wide = Ui.Wide(this, bottom: 10);
        wide.RightMargin = Ui.Dp(this, -12);
        _content.AddView(row, wide);
    }

    private CheckBox Check(string text, bool done, Action<bool> changed)
    {
        var box = new CheckBox(this) { Text = text, Checked = done };
        Ui.Ticks(box);
        Ui.Type(box, 15, Ui.Ink);
        box.SetMinHeight(Ui.Dp(this, 44));
        box.CheckedChange += (_, e) => box.Post(() => changed(e.IsChecked));
        return box;
    }

    // A one-line box with a plus beside it, right where the thing will appear.
    private void AddBox(string key, string hint, Action<string> add)
    {
        var row = Ui.Row(this);
        var box = new EditText(this) { Hint = hint, ImeOptions = ImeAction.Done };
        box.SetSingleLine(true);
        box.InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextFlagCapSentences;
        Ui.Field(box);
        box.Text = _drafts.GetValueOrDefault(key) ?? "";

        void Commit()
        {
            var text = box.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            box.Text = "";
            _drafts.Remove(key);
            _typingIn = null;
            HideKeyboard();
            add(text);
        }

        box.TextChanged += (_, _) =>
        {
            _drafts[key] = box.Text ?? "";
            if (box.HasFocus) _typingIn = key;
        };
        box.EditorAction += (_, e) =>
        {
            if (e.ActionId == ImeAction.Done) Commit();
        };
        var button = Ui.IconButton(this, Resource.Drawable.ic_add, "Add", Ui.Accent);
        button.Background = Ui.Pressable(new Box(this, Look.Now.SelectedFill, Look.Now.SelectedEdge, ticks: true), this);
        button.Click += (_, _) => Commit();

        row.AddView(box, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        row.AddView(button, new LinearLayout.LayoutParams(Ui.Dp(this, 48), ViewGroup.LayoutParams.MatchParent) { LeftMargin = Ui.Dp(this, 8) });
        _content.AddView(row, Ui.Wide(this, bottom: 6));

        if (_typingIn == key)
        {
            box.RequestFocus();
            box.SetSelection(box.Text?.Length ?? 0);
        }
    }

    private void HideKeyboard() =>
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_content.WindowToken, HideSoftInputFlags.None);
}
