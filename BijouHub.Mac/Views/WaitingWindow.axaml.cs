using Avalonia.Controls;
using Avalonia.Interactivity;
using BijouHub.Services;

namespace BijouHub.Mac.Views;

// Shown instead of BijouHub while the sync folder isn't there (Google Drive hasn't started, say). Opening
// anyway would show nothing, and could save that over what's there once it's back.
public partial class WaitingWindow : Window
{
    private readonly string _folder = "";
    private readonly Action? _open;
    private bool _closed;

    public WaitingWindow() => InitializeComponent();

    public WaitingWindow(string folder, Action open) : this()
    {
        _folder = folder;
        _open = open;
        FolderText.Text = folder;
        Closed += (_, _) => _closed = true;
        Opened += async (_, _) => await WaitAsync();
    }

    private async Task WaitAsync()
    {
        while (!_closed && !await DataFolderReady.WaitAsync(_folder, patient: false, give: TimeSpan.FromSeconds(5))) { }
        if (_closed) return;
        _open?.Invoke();
        Close();
    }

    private void Quit_Click(object? sender, RoutedEventArgs e) => Close();
}
