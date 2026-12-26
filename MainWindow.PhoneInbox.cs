using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using BijouHub.Models;
using BijouHub.Services;

namespace BijouHub;

// Notes, goals and ticks made on the phone, folded in as they arrive in the sync folder.
public partial class MainWindow
{
    private void TakePhoneChanges()
    {
        // Not under an open dialog: the project editor saves its own copy of the goals over these.
        if (ComponentDispatcher.IsThreadModal) return;

        try
        {
            var inbox = Path.Combine(DataPaths.SyncDir, PhoneInbox.FolderName);
            if (!Directory.Exists(inbox) || !Directory.EnumerateFiles(inbox, "*.json").Any()) return;

            // The notes editor holds its own copy: save it first, and reload it after.
            if (NotesPanel.Visibility == Visibility.Visible) SaveFreeformNotes();
            _notesBook.Flush();

            var changed = PhoneInbox.TakeFrom(DataPaths.SyncDir, _projects, () => _projectStore.Save(_projects), AppendRichNote);
            _notesBook.Reload();
            ShowPhoneTaskOrder();
            if (changed.Count == 0) return;
            if (_notesInEditor is { } open && changed.Contains(open)) ReloadNotes(open);
            _notesBook.ProjectsChanged();

            _boardBuiltAt = DateTime.MinValue;
            if (IsSessionActive) RefreshSessionGoals();
            if (ProjectDetailPanel.Visibility == Visibility.Visible && _detailProject is { } shown && changed.Contains(shown))
                FillProjectDetail(shown);
        }
        catch (Exception e)
        {
            ErrorLog.Write("Couldn't take in changes from the phone: " + e.Message);
        }
    }

    // Tasks dragged on the phone move here too.
    private void ShowPhoneTaskOrder()
    {
        if (_today == null) return;
        _applyingRemote = true;
        try
        {
            ApplyTaskOrder();
            PinStarredGoals();
        }
        finally
        {
            _applyingRemote = false;
        }
        SaveDailyPlan();
        RefreshGoalScope();
        RefreshSessionTaskPickers();
        RefreshTasksPopout();
    }

    // A line from the phone at the end of a project's own notes, keeping their formatting.
    private static void AppendRichNote(Project project, string line)
    {
        var (rich, was) = (project.FreeformNotesXaml, project.NotesPlainText);
        PhoneInbox.AppendPlain(project, line);
        if (!string.IsNullOrEmpty(rich)) project.FreeformNotesXaml = RichNotes.Refit(rich, was, project.NotesPlainText!); // an older or damaged format: the text carries on
    }
}
