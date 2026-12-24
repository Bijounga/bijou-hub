using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace BijouHub.Mac;

// Home on a narrow, tall window (a monitor turned upright, BijouHub down the left side): today's
// plan goes under My Day instead of beside it, and the project cards share the width out between
// them instead of leaving a gap at the right. Same behavior as Windows.
public partial class MainWindow
{
    private const double BoardCardGap = 14;   // the card's right margin
    private const double BoardCardLeast = 300;
    private const double BoardCardMost = 440;
    private const double BoardCardMostAlone = 620; // one card per row can be wider
    private const double SideBySideAt = 800;  // wide enough for the plan beside the tasks
    private const double FoldInset = 7;       // what a folding section leaves at its side
    private const double NotesBesideAt = 656; // wide enough for the notes beside a project

    private double _boardCardWidth = 340;
    private bool _todayBeside = true;

    private void InitHomeLayout()
    {
        HomePanel.SizeChanged += (_, _) => FitHome();
        ContentArea.SizeChanged += (_, _) => FitNotes();
    }

    // The notes beside a project or its timer, a little under half the page so neither is squeezed. Where
    // that leaves the page too narrow they go under it.
    private void FitNotes()
    {
        var (width, height) = (ContentArea.Bounds.Width, ContentArea.Bounds.Height);
        var beside = width >= NotesBesideAt;
        Place(NotesPanel, row: beside ? 0 : 1, column: beside ? 1 : 0, span: 1);
        NotesPanel.Margin = beside ? new Thickness(0, 22, 22, 22) : new Thickness(28, 14, 28, 20);
        NotesPanel.Width = beside ? Math.Clamp(Math.Floor(width * 0.46), 300, 640) : double.NaN;
        NotesPanel.Height = beside ? double.NaN : Math.Floor(height * 0.4);
    }

    private void FitHome()
    {
        // The panel's width less its margins and scroll bar (always counted, so a scroll bar
        // appearing can't change the answer and set off another round).
        var width = HomePanel.Bounds.Width - HomeContent.Margin.Left - HomeContent.Margin.Right - 16;
        if (width <= 0) return;

        var beside = width >= SideBySideAt;
        if (beside != _todayBeside)
        {
            _todayBeside = beside;
            if (beside)
            {
                Place(TodayGoalsColumn, row: 0, column: 0, span: 1);
                Place(TodayPlanColumn, row: 0, column: 2, span: 1);
                TodayPlanColumn.Margin = new Thickness(0);
            }
            else
            {
                Place(TodayGoalsColumn, row: 0, column: 0, span: 3);
                Place(TodayPlanColumn, row: 1, column: 0, span: 3);
                TodayPlanColumn.Margin = new Thickness(0, 22, 0, 0);
            }
        }

        FitHomeDate();

        width -= FoldInset;
        var columns = Math.Max(1, (int)Math.Floor(width / (BoardCardLeast + BoardCardGap)));
        var card = Math.Min(Math.Floor(width / columns) - BoardCardGap, columns == 1 ? BoardCardMostAlone : BoardCardMost);
        card = Math.Min(Math.Max(card, 240), Math.Max(240, width - BoardCardGap));
        if (Math.Abs(card - _boardCardWidth) <= 0.5) return;

        _boardCardWidth = card;
        if (BoardCards.ItemsSource is IEnumerable<Border> cards)
            foreach (var border in cards) border.Width = card;
    }

    // The date in full, or with the day and month shortened where the window is too narrow for it.
    private void FitHomeDate()
    {
        var full = DateTime.Today.ToString("dddd, MMMM d");
        var room = HomeHeading.Bounds.Width;
        var wide = new FormattedText(full, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HomeDateText.FontFamily, HomeDateText.FontStyle, HomeDateText.FontWeight), HomeDateText.FontSize, null).Width;
        var date = room <= 0 || wide <= room ? full : DateTime.Today.ToString("ddd, MMM d");
        if (HomeDateText.Text != date) HomeDateText.Text = date;
    }

    private static void Place(Control element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }
}
