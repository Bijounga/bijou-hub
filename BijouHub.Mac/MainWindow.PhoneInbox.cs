using System.IO;
using BijouHub.Services;

namespace BijouHub.Mac;

// Notes, goals and ticks made on the phone, folded in as they arrive in the sync folder.
public partial class MainWindow
{
    private void TakePhoneChanges()
    {
        // Not under an open dialog: the project editor saves its own copy of the goals over these.
        if (DialogOpen) return;

        try
        {
            var inbox = Path.Combine(DataPaths.SyncDir, PhoneInbox.FolderName);
            if (!Directory.Exists(inbox) || !Directory.EnumerateFiles(inbox, "*.json").Any()) return;

            // The notes box holds its own copy: save it first, and reload it after.
            SaveProjectNotes();
            var changed = PhoneInbox.TakeFrom(DataPaths.SyncDir, _projects, () => _projectStore.Save(_projects));
            ShowPhoneTaskOrder();
            if (changed.Count == 0) return;
            if (_notesLoadedFor is { } open && changed.Contains(open)) ReloadNotes(open);

            _boardBuiltAt = DateTime.MinValue;
            if (IsSessionActive) RefreshSessionGoals();
            if (ProjectPanel.IsVisible && _detailProject is { } shown && changed.Contains(shown))
                ShowProject(shown);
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
        RefreshSessionTaskPickers();
        RefreshTasksPopout();
    }
}
