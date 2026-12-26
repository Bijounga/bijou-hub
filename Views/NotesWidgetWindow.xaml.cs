using System.Windows;
using System.Windows.Input;
using BijouHub.Services;

namespace BijouHub.Views;

// Notes to keep on a second monitor: type, and it's saved. A tab for general notes, one for each topic or project
// that's added, and all of them at once (see NotesPad).
public partial class NotesWidgetWindow : Window
{
    private readonly NotesBook _book;

    public NotesPad Pad { get; }

    public NotesWidgetWindow(NotesBook book, string? tab = null)
    {
        InitializeComponent();
        WidgetLook.CleanEdge(this);
        _book = book;
        Pad = new NotesPad(book, home: false, start: tab);
        PadHolder.Child = Pad;
        SavedText.Text = book.Status;
        book.StatusChanged += ShowStatus;

        Activated += (_, _) => book.Reload();
        Closing += (_, _) => book.Flush();
        Closed += (_, _) =>
        {
            Pad.Detach();
            book.StatusChanged -= ShowStatus;
        };

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 200;
    }

    public void SetTextSize(double size) => Pad.SetTextSize(size);

    private void ShowStatus() => SavedText.Text = _book.Status;

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
