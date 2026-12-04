using System.Windows;
using System.Windows.Interop;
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
            var changed = PhoneInbox.TakeFrom(DataPaths.SyncDir, _projects, () => _projectStore.Save(_projects));
            if (changed.Count == 0) return;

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
}
