using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub;

// BijouHub open on another computer as well. What's saved there shows here soon after it arrives in the sync folder,
// and is never saved over (see ProjectStore and DailyPlanStore).
public partial class MainWindow
{
    private bool _takingNews;

    private void InitOtherComputer()
    {
        // An open dialog has its own copy of what it edits, and puts that back when it closes.
        _projectStore.Hold = _dailyStore.Hold = () => ComponentDispatcher.IsThreadModal;

        // Not right away: what's being saved may be in the middle of changing a list on screen.
        _projectStore.NewsFound = _dailyStore.NewsFound = () => Dispatcher.BeginInvoke(TakeNews, DispatcherPriority.Background);

        _projectStore.Format = RichNotes.Refit;
        _projectStore.BeforeTaking = () =>
        {
            ReadNotesEditor();
            _notesBook.Flush(saveProjects: false);
        };
        _projectStore.Taken = ShowVideoNews;
        _projectStore.InUse = project => project == _activeProject;

        _dailyStore.OnGoogle = () => GoogleMode;
        _dailyStore.Shown = PlanOnScreen;
        _dailyStore.Taken = ShowPlanNews;

        Activated += (_, _) => TakeNews();
        Dispatcher.BeginInvoke(FillInPlainNotes, DispatcherPriority.ApplicationIdle);
    }

    // Looked at every 20 seconds (see RefreshLoggedTime), on coming back to the window, and when a save finds it.
    private async void TakeNews()
    {
        if (_takingNews || ComponentDispatcher.IsThreadModal) return;
        TakeCalendarNews();
        _notesBook.Reload();
        var (videos, day) = (_projectStore.HasNews, _dailyStore.HasNews);
        if (!videos && !day) return;

        _takingNews = true;
        try
        {
            // The first look can take a moment: a cloud drive only fetches the file then.
            await Task.Run(() =>
            {
                if (videos) _projectStore.Fetch();
                if (day) _dailyStore.Fetch();
            });
            if (ComponentDispatcher.IsThreadModal) return;
            if (videos) _projectStore.TakeNews(_projects);
            if (day) _dailyStore.TakeNews();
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
        // Before anything else: the open editor would put its old notes back.
        if (_notesInEditor is { } open && changed.Contains(open) && _projects.Contains(open)) ReloadNotes(open);

        _boardBuiltAt = DateTime.MinValue;
        ReloadChannels();
        RebuildProjectRows();
        if (IsSessionActive) RefreshSessionGoals();
        if (ProjectDetailPanel.Visibility == Visibility.Visible && _detailProject is { } shown && changed.Contains(shown))
        {
            if (_projects.Contains(shown))
            {
                ProjectDetailName.Text = shown.Name;
                FillProjectDetail(shown);
            }
            else
            {
                _notesInEditor = null; // deleted on the other computer
                ShowHome();
            }
        }
        if (HomePanel.Visibility == Visibility.Visible)
        {
            RefreshDailyProjectCombo();
            _ = RefreshBoardAsync();
        }
    }

    // The open video's notes changed on the other computer. The cursor stays in the line it was in, and the page where
    // it was scrolled to.
    private void ReloadNotes(Project project)
    {
        var paragraphs = RichNotes.Paragraphs(NotesRichBox.Document.Blocks).ToList();
        var (caret, scrolled) = (NotesRichBox.CaretPosition, NotesRichBox.VerticalOffset);
        var line = caret.Paragraph is { } at ? paragraphs.IndexOf(at) : -1;
        var (text, before) = line < 0 ? ("", 0) : (TextOf(paragraphs[line]), new TextRange(paragraphs[line].ContentStart, caret).Text.Length);

        LoadFreeformNotes(project);
        if (line >= 0)
        {
            var now = RichNotes.Paragraphs(NotesRichBox.Document.Blocks).ToList();
            var same = Enumerable.Range(0, now.Count).Where(i => TextOf(now[i]) == text).OrderBy(i => Math.Abs(i - line)).Select(i => now[i]).FirstOrDefault()
                ?? now.ElementAtOrDefault(Math.Min(line, now.Count - 1));
            if (same != null)
            {
                var spot = same.ContentStart;
                while (spot.GetPositionAtOffset(1) is { } next && next.CompareTo(same.ContentEnd) <= 0 && new TextRange(same.ContentStart, spot).Text.Length < before) spot = next;
                NotesRichBox.CaretPosition = spot;
            }
        }
        KeepScrolled(NotesRichBox, scrolled);

        static string TextOf(Paragraph paragraph) => new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
    }

    // Moving the cursor scrolls to it a moment later, so this goes after that as well.
    private void KeepScrolled(TextBoxBase box, double offset)
    {
        box.ScrollToVerticalOffset(offset);
        Dispatcher.BeginInvoke(() => box.ScrollToVerticalOffset(offset), DispatcherPriority.ContextIdle);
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

        RefreshGoalScope();
        UpdateDailyProgress();
        RefreshPastNotes();
        RefreshSessionTaskPickers();
        RefreshTasksPopout();
        BroadcastDeckGoals();
    }

    private void ShowNotesNews(string notes)
    {
        var (before, caret) = (DailyNotesBox.Text, DailyNotesBox.CaretIndex);
        if (NoteText.Same(before, notes)) return;
        var scrolled = DailyNotesBox.VerticalOffset;
        DailyNotesBox.Text = notes;
        DailyNotesBox.CaretIndex = NoteText.Caret(before, caret, notes);
        KeepScrolled(DailyNotesBox, scrolled);
        ShowNotesHint();
    }

    // Until 1.53.2 the plain copy of a video's notes, which the Mac, the phone and the backup go by, left out lists,
    // tables and links. One video at a time, whenever there's nothing else to do.
    private async void FillInPlainNotes()
    {
        var filled = false;
        foreach (var project in _projects.ToList())
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (project == _notesInEditor || RichNotes.Open(project.FreeformNotesXaml) is not { } notes) continue;
            var text = RichNotes.PlainText(notes);
            if (NoteText.Same(text, project.NotesPlainText)) continue;
            project.NotesPlainText = text;
            NoteBackups.Keep(project);
            filled = true;
        }
        if (!filled) return;
        _notesBook.ProjectsChanged();
        _projectStore.Save(_projects);
    }
}
