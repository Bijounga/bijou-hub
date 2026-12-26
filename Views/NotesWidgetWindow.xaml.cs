using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using BijouHub.Services;

namespace BijouHub.Views;

// A notes pad to keep on a second monitor: type, and it's saved. One plain text, shared between your
// computers through the sync folder.
public partial class NotesWidgetWindow : Window
{
    private readonly NotesStore _store;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private bool _loading;
    private bool _dirty;

    public NotesWidgetWindow(NotesStore store)
    {
        InitializeComponent();
        WidgetLook.CleanEdge(this);
        _store = store;
        _saveTimer.Tick += (_, _) => { if (NotesBox.IsReadOnly) FirstLoad(); else Flush(); };
        FirstLoad();

        Activated += (_, _) => ReloadIfClean();
        Closing += (_, _) => Flush();

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 200;
    }

    public void SetTextSize(double size) => NotesBox.FontSize = 14 * size;

    // The file changed under the pad (a phone edit, the other computer): show it. With something typed
    // here that isn't saved yet, saving that puts the two together.
    public void ReloadIfClean()
    {
        if (!_dirty && _store.HasNews) Load();
    }

    // Nothing can be typed until the notes are in: typed into an empty pad, it would be saved over them.
    private void FirstLoad()
    {
        NotesBox.IsReadOnly = !Load();
        if (NotesBox.IsReadOnly)
        {
            SavedText.Text = "waiting for the folder";
            _saveTimer.Start();
        }
        else _saveTimer.Stop();
    }

    // False when the file can't be read right now; what's shown stays, and the next look tries again.
    private bool Load()
    {
        if (_store.Load() is not { } text) return false;
        Show(text);
        SavedText.Text = "";
        return true;
    }

    private void Show(string text)
    {
        _loading = true;
        var (before, caret, scrolled) = (NotesBox.Text, NotesBox.CaretIndex, NotesBox.VerticalOffset);
        NotesBox.Text = text;
        NotesBox.CaretIndex = NoteText.Caret(before, caret, text);
        NotesBox.ScrollToVerticalOffset(scrolled);
        _loading = false;
    }

    private void NotesBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_loading) return;
        _dirty = true;
        SavedText.Text = "…";
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Flush()
    {
        _saveTimer.Stop();
        if (!_dirty) return;
        try
        {
            var typed = NotesBox.Text;
            var saved = _store.Save(typed);
            if (saved != typed) Show(saved);
            _dirty = false;
            SavedText.Text = "saved";
        }
        catch
        {
            SavedText.Text = "not saved yet"; // the sync folder is busy: again in a moment
            _saveTimer.Start();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
