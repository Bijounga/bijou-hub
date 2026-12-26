using System.Windows;
using System.Windows.Media;
using BijouHub.Services;

namespace BijouHub.Views;

public partial class ThemeWindow : Window
{
    public record ThemeOption(string Name, string DisplayName, string Group, Brush Wall, Brush Panel, Brush Tile, Brush Ink, Brush Accent, Brush Second, CornerRadius Corner, CornerRadius Inner);

    // Display names match BijouDocs / BijouMusic / Bijou Footage. The colors are a hand-picked summary of each
    // look (wallpaper, panel, tile, words, strong color, second color, roundness), not values read out of the
    // theme files: loading every theme just to draw its picture would be wasteful.
    private const string Calm = "Calm", Bold = "Bold", Throwback = "Throwbacks";

    private static readonly (string Name, string DisplayName, string Group, string Wall, string Panel, string Tile, string Ink, string Accent, string Second, int Round)[] Catalog =
    {
        ("Scholar", "Scholar", Calm, "#12412F", "#F3F5EF", "#FFFFFF", "#10201A", "#0E5A41", "#C48A1C", 4),
        ("ScholarDark", "Scholar Dark", Calm, "#0A1712", "#111C17", "#1A2922", "#EFEBDD", "#7CC9A5", "#D9A441", 4),
        ("Midnight", "Midnight", Calm, "#0C1526", "#0D0F14", "#181B22", "#ECE9E2", "#4FD1C5", "#4FD1C5", 4),
        ("GlassLight", "Liquid Glass", Calm, "#5E93BE,#CFE0EA", "#B8FFFFFF", "#D8FFFFFF", "#1D1D1F", "#0068D6", "#0068D6", 6),
        ("GlassDark", "Liquid Glass Dark", Calm, "#5B4A66,#101620", "#8C14161C", "#40FFFFFF", "#F5F5F7", "#4AA8FF", "#4AA8FF", 6),
        ("Light", "MacBook Light", Calm, "#DDE3EC", "#F5F5F7", "#FFFFFF", "#1D1D1F", "#0A64C8", "#0A64C8", 4),
        ("Dark", "Dark", Calm, "#030405", "#0B0E0F", "#14191B", "#EAF6F8", "#33E1FF", "#33E1FF", 3),
        ("Monochrome", "Monochrome", Calm, "#141519", "#1C1D21", "#26272C", "#E8E8E8", "#E8E8E8", "#A3A3A3", 3),
        ("Editorial", "Editorial", Bold, "#F1F0EC", "#F1F0EC", "#FFFFFF", "#0A0A0A", "#CF2E0A", "#0A0A0A", 0),
        ("NervClassic", "NERV Classic", Bold, "#030405", "#071013", "#0A1418", "#DFF9FF", "#33E1FF", "#FF9A2E", 0),
        ("HighContrast", "High Contrast", Bold, "#000000", "#0B0B0B", "#161616", "#FFFFFF", "#00E5FF", "#FFD400", 2),
        ("Studio", "Studio", Bold, "#0D1020", "#12152A", "#1D2140", "#E9ECFF", "#927EFF", "#5C8CFF", 4),
        ("DoodleClub", "Doodle Club", Bold, "#2459A6", "#FFFDF4", "#FFFFFF", "#26263F", "#2459A6", "#F2B705", 6),
        ("Fable", "Fable", Bold, "#CDB277", "#F2E6C4", "#FBF4DC", "#3B2814", "#9C2B2B", "#9C2B2B", 2),
        ("Fantasy", "Earthen", Bold, "#1B1007", "#2B1A0C", "#3A2614", "#F1DFB8", "#D4AF37", "#D4AF37", 3),
        ("Aero", "Frutiger Aero", Throwback, "#4E9FDC,#A9D98A", "#D8F0FAFF", "#F2FFFFFF", "#0B2545", "#0F9FDB", "#59C233", 6),
        ("AeroDark", "Frutiger Aero Dark", Throwback, "#0B2146,#0A1120", "#D0101A2C", "#22324F", "#EEF4FB", "#4CC2FF", "#3EF0C4", 6),
        ("Aqua", "Frutiger Aqua", Throwback, "#2BB7CF,#0B7F96", "#D8ECFCFD", "#F2FFFFFF", "#06303A", "#0A8A99", "#FF8A6A", 6),
        ("Vaporwave", "Vaporwave", Throwback, "#FF9BD8,#5B3BB0", "#EAE0FF", "#F9F2FF", "#2A1A4A", "#E43DAE", "#B967FF", 2),
        ("Y2kChrome", "Y2K Chrome", Throwback, "#2E1A02", "#D3D8DE", "#F1F3F5", "#1F242A", "#D97F0A", "#F29A17", 2),
        ("Y2kGunmetal", "Y2K Gunmetal", Throwback, "#170C00", "#30343A", "#3D424A", "#E9EDF1", "#F29A17", "#F29A17", 2),
        ("Dos", "MS-DOS", Throwback, "#4F9BC9", "#C0C0C0", "#FFFFFF", "#000000", "#000080", "#000080", 0),
    };

    // One color, or two for a wallpaper that runs from one to the other.
    private static Brush Hex(string hex)
    {
        var parts = hex.Split(',').Select(h => (Color)ColorConverter.ConvertFromString(h)).ToArray();
        Brush brush = parts.Length == 1 ? new SolidColorBrush(parts[0]) : new LinearGradientBrush(parts[0], parts[1], 65);
        brush.Freeze();
        return brush;
    }

    private readonly AppSettingsStore _settingsStore;
    private bool _isLoading = true;

    public ThemeWindow(AppSettingsStore settingsStore)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _settingsStore = settingsStore;

        var options = Catalog.Select(t => new ThemeOption(t.Name, t.DisplayName, t.Group, Hex(t.Wall), Hex(t.Panel), Hex(t.Tile), Hex(t.Ink), Hex(t.Accent), Hex(t.Second),
            new CornerRadius(t.Round == 0 ? 0 : t.Round + 4), new CornerRadius(t.Round))).ToList();

        var view = new System.Windows.Data.ListCollectionView(options);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(ThemeOption.Group)));
        ThemesList.ItemsSource = view;
        ThemesList.SelectedItem = options.FirstOrDefault(o => o.Name == ThemeService.CurrentThemeName)
                                   ?? options[0];
        ThemesList.ScrollIntoView(ThemesList.SelectedItem);
        _isLoading = false;
    }

    private void ThemesList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        if (ThemesList.SelectedItem is not ThemeOption option) return;

        ThemeService.Apply(option.Name);
        DarkTitleBar.Apply(this);
        if (Owner != null) DarkTitleBar.Apply(Owner);
        if (Owner is MainWindow mainWindow) mainWindow.RefreshThemeChrome();

        var settings = _settingsStore.Load();
        settings.ThemeName = option.Name;
        _settingsStore.Save(settings);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
