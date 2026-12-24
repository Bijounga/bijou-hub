using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BijouHub;

// Home on a narrow, tall window (a monitor turned upright, BijouHub down the left side): today's
// plan goes under My Day instead of beside it, and the project cards share the width out between
// them instead of leaving a gap at the right.
public partial class MainWindow
{
    private const double BoardCardGap = 14;   // the card's right margin
    private const double BoardCardLeast = 300;
    private const double BoardCardMost = 440;
    private const double BoardCardMostAlone = 620; // one card per row can be wider
    private const double SideBySideAt = 800;  // wide enough for the plan beside the tasks
    private const double FoldInset = 10;      // what a folding section leaves at its sides
    private const double NotesBesideAt = 600; // wide enough for the notes beside a project

    private bool _todayBeside = true;

    private void InitHomeLayout()
    {
        Resources["BoardCardWidth"] = 340.0;
        HomePanel.SizeChanged += (_, _) => FitHome();
        ContentArea.SizeChanged += (_, _) => FitNotes();
    }

    // The notes beside a project or its timer, a little under half the page so neither is squeezed. Where
    // that leaves the page too narrow they go under it.
    private void FitNotes()
    {
        var (width, height) = (ContentArea.ActualWidth, ContentArea.ActualHeight);
        var beside = width >= NotesBesideAt;
        Place(NotesPanel, row: beside ? 0 : 1, column: beside ? 1 : 0, span: 1);
        NotesPanel.Margin = beside ? new Thickness(24, 0, 0, 0) : new Thickness(0, 14, 0, 0);
        NotesPanel.Width = beside ? Math.Clamp(Math.Floor(width * 0.46), 300, 640) : double.NaN;
        NotesPanel.Height = beside ? double.NaN : Math.Floor(height * 0.42);
    }

    private void FitHome()
    {
        // The panel's own width less its scroll bar (always counted, so a scroll bar appearing
        // can't change the answer and set off another round).
        var width = HomePanel.ActualWidth - 22;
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
        if (Math.Abs(card - (double)Resources["BoardCardWidth"]) > 0.5) Resources["BoardCardWidth"] = card;
    }

    // The date in full, or with the day and month shortened where the window is too narrow for it.
    private string HomeDate()
    {
        var full = DateTime.Today.ToString("dddd, MMMM d");
        if (HomeWelcomeText.Parent is not FrameworkElement { ActualWidth: > 0 } box) return full;
        var wide = new FormattedText(full, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(HomeWelcomeText.FontFamily, HomeWelcomeText.FontStyle, HomeWelcomeText.FontWeight, HomeWelcomeText.FontStretch),
            HomeWelcomeText.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
        return wide <= box.ActualWidth ? full : DateTime.Today.ToString("ddd, MMM d");
    }

    private void FitHomeDate()
    {
        if (Reveals.ContainsKey(HomeWelcomeText)) return; // still being typed; this runs again when it's done
        var date = HomeDate();
        if (HomeWelcomeText.Text != date) HomeWelcomeText.Text = date;
    }

    private static void Place(FrameworkElement element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }
}
