using System.Windows;
using BijouHub.Models;
using BijouHub.Services;
using BijouHub.Views;

namespace BijouHub;

// Notes with tabs, on Home and in the notes widget: what's typed there goes through Services.NotesBook to the notepad's
// file, a topic's, a project's own notes, or today's.
public partial class MainWindow
{
    private NotesBook _notesBook = null!;
    private NotesPad? _homeNotes;

    private void InitNotes()
    {
        _notesBook = new NotesBook(
            new(_settingsStore.Load, change =>
            {
                var settings = _settingsStore.Load();
                change(settings);
                _settingsStore.Save(settings);
            }),
            () => _projects, TakePadNotes, () => DailyNotesBox.Text, text => DailyNotesBox.Text = text);
        DailyNotesBox.TextChanged += (_, _) => _notesBook.TodayChanged();
        _notesBook.StatusChanged += () => NotesTrouble.Text = _notesBook.Trouble;
        NotesTrouble.Text = _notesBook.Trouble;

        // The same notes are open in both editors: each hands over what's typed before the other one's written in.
        NotesRichBox.LostKeyboardFocus += (_, _) => { if (_projectNotesTimer.IsEnabled) SaveFreeformNotes(); };

        NotesHolder.Child = null;
        TodayNotes.Visibility = Visibility.Visible;
        _homeNotes = new NotesPad(_notesBook, home: true, today: TodayNotes);
        _homeNotes.ProjectWanted += OpenProjectOfNotes;
        NotesHolder.Child = _homeNotes;
        FitHomeNotes();
    }

    // Beside the week they get what's left of the window; under the rest of the page they have to ask for it.
    private void FitHomeNotes()
    {
        if (_homeNotes != null) _homeNotes.Tall = _homeShape == HomeShape.Three ? 118 : 240;
    }

    // What was typed for a project outside its own page. The page keeps its formatting.
    private void TakePadNotes(Project project, string text, bool save)
    {
        if (_notesInEditor == project && _projectNotesTimer.IsEnabled)
        {
            // Typed on the page too, a moment ago: every line of both.
            ReadNotesEditor();
            text = NoteText.Join(text, project.NotesPlainText, new HashSet<string>(), new HashSet<string>());
        }
        var (rich, was) = (project.FreeformNotesXaml, project.NotesPlainText);
        if (NoteText.Same(was, text)) return;
        project.NotesPlainText = text;
        if (!string.IsNullOrEmpty(rich)) project.FreeformNotesXaml = RichNotes.Refit(rich, was, text); // as when the phone adds a line
        NoteBackups.Keep(project);
        if (_notesInEditor == project) ReloadNotes(project);
        _notesBook.ProjectsChanged();
        if (save) _projectStore.Save(_projects);
    }

    private void OpenProjectOfNotes(string key)
    {
        if (_notesBook.ProjectOf(key) is not { } project) return;
        BringToFront();
        SelectProjectAndShowDetail(project);
    }
}
