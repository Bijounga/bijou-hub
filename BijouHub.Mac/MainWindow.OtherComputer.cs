using Avalonia.Threading;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub.Mac;

// BijouHub open on another computer as well. What's saved there shows here soon after it arrives in the sync folder,
// and is never saved over (see ProjectStore and DailyPlanStore). Same behavior as Windows.
public partial class MainWindow
{
    private bool _takingNews;

    // An open dialog has its own copy of what it edits, and puts that back when it closes.
    private bool DialogOpen => OwnedWindows.Any(w => w.IsVisible);

    private void InitOtherComputer()
    {
        WatchStores();
        Activated += (_, _) => TakeNews();
    }

    // The stores there are now: choosing another sync folder makes new ones.
    private void WatchStores()
    {
        _projectStore.Hold = _dailyStore.Hold = () => DialogOpen;

        // Not right away: what's being saved may be in the middle of changing a list on screen.
        _projectStore.NewsFound = _dailyStore.NewsFound = () => Dispatcher.UIThread.Post(TakeNews, DispatcherPriority.Background);

        _projectStore.BeforeTaking = () => ReadNotesBox();
        _projectStore.Taken = ShowVideoNews;
        _projectStore.InUse = project => project == _activeProject;

        _dailyStore.OnGoogle = () => GoogleMode;
        _dailyStore.Shown = PlanOnScreen;
        _dailyStore.Taken = ShowPlanNews;
    }

    // Looked at every 20 seconds (see RefreshLoggedTime), on coming back to the window, and when a save finds it.
    private async void TakeNews()
    {
        if (_takingNews || DialogOpen) return;
        TakeCalendarNews();
        var (projectStore, dailyStore) = (_projectStore, _dailyStore);
        var (videos, day) = (projectStore.HasNews, dailyStore.HasNews);
        if (!videos && !day) return;

        _takingNews = true;
        try
        {
            // The first look can take a moment: a cloud drive only fetches the file then.
            await Task.Run(() =>
            {
                if (videos) projectStore.Fetch();
                if (day) dailyStore.Fetch();
            });
            if (DialogOpen) return;
            if (videos && projectStore == _projectStore) projectStore.TakeNews(_projects);
            if (day && dailyStore == _dailyStore) dailyStore.TakeNews();
        }
        catch (Exception e)
        {
            ErrorLog.Write("Couldn't take in what another computer saved: " + e);
        }
        finally
        {
            _takingNews = false;
        }
    }

    private void ShowVideoNews(List<Project> changed)
    {
        foreach (var project in changed) NoteBackups.Keep(project);
        // Before anything else: the notes box would put its old text back.
        if (_notesLoadedFor is { } open && changed.Contains(open)) ReloadNotes(open);

        _boardBuiltAt = DateTime.MinValue;
        ReloadChannels();
        RebuildProjectRows();
        if (IsSessionActive) RefreshSessionGoals();
        if (ProjectPanel.IsVisible && _detailProject is { } shown && changed.Contains(shown))
        {
            if (_projects.Contains(shown)) ShowProject(shown);
            else ShowHome(); // deleted on the other computer
        }
        if (HomePanel.IsVisible)
        {
            RefreshDailyProjectCombo();
            _ = RefreshBoardAsync();
        }
    }

    // The notes of the video in the box changed elsewhere. Someone typing here keeps their place.
    private void ReloadNotes(Project project)
    {
        if (!_projects.Contains(project))
        {
            _notesLoadedFor = null;
            return;
        }
        var (before, caret) = (NotesBox.Text ?? "", NotesBox.CaretIndex);
        var now = project.NotesPlainText ?? "";
        if (now == before) return;
        NotesBox.Text = now;
        NotesBox.CaretIndex = NoteText.Caret(before, caret, now);
        _projectNotesTimer.Stop();
    }

    // The day as it's on screen, with the notes typed so far.
    private DailyPlan? PlanOnScreen()
    {
        if (_today == null || _loadingDailyPlan) return null;
        _today.Goals = _dailyGoals.ToList();
        _today.Notes = string.IsNullOrWhiteSpace(DailyNotesBox.Text) ? null : DailyNotesBox.Text;
        return _today;
    }

    private void ShowPlanNews(DailyPlan plan)
    {
        if (_today?.Date != plan.Date || _loadingDailyPlan) return;
        _applyingRemote = true;
        try
        {
            foreach (var goal in _dailyGoals.ToList())
            {
                if (PlanNews.Find(plan.Goals, goal) is { } news)
                {
                    goal.Take(news);
                    plan.Goals.Remove(news);
                }
                else
                {
                    goal.PropertyChanged -= DailyGoal_PropertyChanged;
                    _dailyGoals.Remove(goal);
                }
            }
            foreach (var goal in plan.Goals)
            {
                goal.PropertyChanged += DailyGoal_PropertyChanged;
                _dailyGoals.Add(goal);
            }
            ApplyTaskOrder();
            PinStarredGoals();
            ShowNotesNews(plan.Notes ?? "");
        }
        finally
        {
            _applyingRemote = false;
        }
        (_today.CarryOverHandled, _today.Extra) = (plan.CarryOverHandled, plan.Extra);

        RefreshGoalScope(); // the session's picker and the task widget too
        UpdateDailyProgress();
        RefreshPastNotes();
        BroadcastDeckGoals();
    }

    private void ShowNotesNews(string notes)
    {
        var (before, caret) = (DailyNotesBox.Text ?? "", DailyNotesBox.CaretIndex);
        if (NoteText.Same(before, notes)) return;
        DailyNotesBox.Text = notes;
        DailyNotesBox.CaretIndex = NoteText.Caret(before, caret, notes);
        SummarizeNotes();
    }
}
