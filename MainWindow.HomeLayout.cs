using System.Windows;
using BijouHub.Services;
using System.Windows.Controls;
using System.Windows.Media;

namespace BijouHub;

// Everything's size and place. The whole window is drawn bigger where there's room for it (Services.UiScale),
// and Home's tiles sit three across, two across, or one under the other, so a wide screen is filled and an
// upright one isn't squeezed.
public partial class MainWindow
{
    private const double TileGap = 16;
    private const double BoardCardLeast = 300;
    private const double NotesBesideAt = 600; // wide enough for the notes beside a project

    private enum HomeShape { None, One, Two, Three }
    private HomeShape _homeShape = HomeShape.None;
    private double _zoom = 1; // what the user picked, on top of what the window's size asks for

    private void InitHomeLayout()
    {
        Resources["BoardCardWidth"] = 320.0;
        BoardCards.Margin = new Thickness(0, 0, -TileGap, -TileGap); // each card brings its own gap
        HomePanel.SizeChanged += (_, _) => FitHome();
        ContentArea.SizeChanged += (_, _) => FitNotes();
        SizeChanged += (_, _) => FitScale();
        ProjectDetailPanel.SizeChanged += (_, e) => DockPanel.SetDock(ProjectButtons, e.NewSize.Width >= 700 ? Dock.Right : Dock.Top);
        ProjectProgressTrack.SizeChanged += (_, e) => { if (e.WidthChanged) FillProjectBar(); };
        SidebarSurface.SizeChanged += (_, _) => CutGlass();
        ContentSurface.SizeChanged += (_, _) => CutGlass();
        FitScale();
    }

    // Shows the blurred wallpaper only behind the two panels, with their rounded corners. (Liquid Glass; other
    // themes have nothing there to show.)
    private void CutGlass()
    {
        if (TryFindResource("GlassBrush") is null) return;
        var radius = TryFindResource("PanelRadius") is CornerRadius corner ? corner.TopLeft : 0;
        var shape = new GeometryGroup();
        foreach (var panel in new[] { SidebarSurface, ContentSurface })
            if (panel.IsVisible && panel.ActualWidth > 0)
                shape.Children.Add(new RectangleGeometry(new Rect(panel.TranslatePoint(new Point(), GlassLayer), panel.RenderSize), radius, radius));
        shape.Freeze();
        GlassLayer.Clip = shape;
    }

    private void FitScale()
    {
        if (ActualWidth > 0) UiScale.Set(UiScale.For(ActualWidth, ActualHeight));
        var scale = Math.Round(_zoom * UiScale.Current, 3);
        if (Math.Abs(AppScaleTransform.ScaleX - scale) < 0.001) return;
        AppScaleTransform.ScaleX = scale;
        AppScaleTransform.ScaleY = scale;
        UiScale.ShowMenusAt(scale);
    }

    // The notes beside a project or its timer, a little under half the page so neither is squeezed. Where
    // that leaves the page too narrow they go under it.
    private void FitNotes()
    {
        var (width, height) = (ContentArea.ActualWidth, ContentArea.ActualHeight);
        var beside = width >= NotesBesideAt;
        Place(NotesPanel, row: beside ? 0 : 1, column: beside ? 1 : 0, span: 1);
        NotesPanel.Margin = beside ? new Thickness(TileGap, 0, 0, 0) : new Thickness(0, TileGap, 0, 0);
        NotesPanel.Width = beside ? Math.Clamp(Math.Floor(width * 0.4), 300, 640) : double.NaN;
        NotesPanel.Height = beside ? double.NaN : Math.Floor(height * 0.42);
    }

    private void FitHome()
    {
        // The panel's own width less its scroll bar (always counted, so a scroll bar appearing
        // can't change the answer and set off another round).
        var width = HomePanel.ActualWidth - 22;
        if (width <= 0) return;

        // The way to planning the day goes under the date where there's no room beside it.
        var headBeside = width >= 660;
        DockPanel.SetDock(PlanDayButton, headBeside ? Dock.Right : Dock.Bottom);
        PlanDayButton.Margin = headBeside ? new Thickness(20, 0, 0, 0) : new Thickness(0, 12, TileGap - 4, 0);

        Arrange(width >= 1180 ? HomeShape.Three : width >= 720 ? HomeShape.Two : HomeShape.One);
        FitHomeDate();

        // The project cards share the whole width between them.
        var columns = Math.Max(1, (int)Math.Floor((width + TileGap) / (BoardCardLeast + TileGap)));
        var card = Math.Floor((width + TileGap) / columns) - TileGap;
        if (Math.Abs(card - (double)Resources["BoardCardWidth"]) > 0.5) Resources["BoardCardWidth"] = card;
    }

    private void Arrange(HomeShape shape)
    {
        if (shape == _homeShape) return;
        _homeShape = shape;
        FitHomeNotes();
        var (columns, rows) = (HomeGrid.ColumnDefinitions, HomeGrid.RowDefinitions);
        columns.Clear();
        rows.Clear();
        foreach (var share in shape switch { HomeShape.Three => new[] { 5.0, 4.0, 3.2 }, HomeShape.Two => new[] { 3.0, 2.1 }, _ => new[] { 1.0 } })
            columns.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        for (var i = 0; i < 9; i++) rows.Add(new RowDefinition { Height = GridLength.Auto });

        // One tile's place. Gaps go to its right and under it, except at the right edge.
        void Tile(FrameworkElement tile, int row, int column, int span = 1, int down = 1)
        {
            Place(tile, row, column, span);
            Grid.SetRowSpan(tile, down);
            if (tile != HomeHead) tile.Margin = new Thickness(0, 0, column + span >= columns.Count ? 0 : TileGap, TileGap);
        }

        switch (shape)
        {
            case HomeShape.Three:
                Tile(HomeHead, 0, 0, 3);
                Tile(NextUpCard, 1, 0, 2);
                Tile(DailyTargetButton, 1, 2);
                Tile(TodayGoalsColumn, 2, 0, down: 2);
                Tile(TodayPlanColumn, 2, 1, down: 2);
                Tile(WeekTile, 2, 2);
                Tile(NotesTile, 3, 2);
                Tile(ProjectsTile, 4, 0, 3);
                rows[3].Height = new GridLength(1, GridUnitType.Star); // the notepad takes what's left of the window
                break;
            case HomeShape.Two:
                Tile(HomeHead, 0, 0, 2);
                Tile(NextUpCard, 1, 0, 2);
                Tile(TodayGoalsColumn, 2, 0, down: 2);
                Tile(DailyTargetButton, 2, 1);
                Tile(TodayPlanColumn, 3, 1);
                Tile(NotesTile, 4, 0);
                Tile(WeekTile, 4, 1);
                Tile(ProjectsTile, 5, 0, 2);
                rows[3].Height = new GridLength(1, GridUnitType.Star);
                break;
            default:
                var row = 0;
                foreach (var tile in new FrameworkElement[] { HomeHead, NextUpCard, DailyTargetButton, TodayGoalsColumn, TodayPlanColumn, WeekTile, NotesTile, ProjectsTile }) Tile(tile, row++, 0);
                break;
        }
    }

    // Home's tiles in the order the eye meets them.
    private IEnumerable<FrameworkElement> HomeTiles() => new FrameworkElement[] { HomeHead, NextUpCard, DailyTargetButton, TodayGoalsColumn, TodayPlanColumn, WeekTile, NotesTile, ProjectsTile };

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
