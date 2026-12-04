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

            // An open notes editor holds its own copy: save it first, and reload it after.
            var editing = NotesPanel.Visibility == Visibility.Visible ? _detailProject : null;
            if (editing != null) SaveFreeformNotes();

            var changed = PhoneInbox.TakeFrom(DataPaths.SyncDir, _projects, () => _projectStore.Save(_projects), AppendRichNote);
            _notesWidget?.ReloadIfClean();
            ShowPhoneTaskOrder();
            if (changed.Count == 0) return;
            if (editing != null && changed.Contains(editing)) LoadFreeformNotes(editing);

            _boardBuiltAt = DateTime.MinValue;
            if (IsSessionActive) RefreshSessionGoals();
            if (ProjectDetailPanel.Visibility == Visibility.Visible && _detailProject is { } shown && changed.Contains(shown))
                ShowProjectDetail(shown);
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
        string? rich = null;
        if (!string.IsNullOrEmpty(project.FreeformNotesXaml))
        {
            try
            {
                var document = new FlowDocument();
                using var before = new MemoryStream(Convert.FromBase64String(project.FreeformNotesXaml));
                new TextRange(document.ContentStart, document.ContentEnd).Load(before, DataFormats.XamlPackage);
                document.Blocks.Add(new Paragraph(new Run(line)));
                using var after = new MemoryStream();
                new TextRange(document.ContentStart, document.ContentEnd).Save(after, DataFormats.XamlPackage);
                rich = Convert.ToBase64String(after.ToArray());
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                // an older or damaged format: the plain text carries the notes on
            }
        }
        PhoneInbox.AppendPlain(project, line);
        project.FreeformNotesXaml = rich;
    }
}
