using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BijouHub.Mac.Services;
using BijouHub.Mac.Views;
using BijouHub.Services;

namespace BijouHub.Mac;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The saved theme goes on before the window exists, so it never flashes the default.
        MacThemeService.Apply(new AppSettingsStore().Load().ThemeName);

        // A bug in a side window shouldn't take down a running session: log it and carry on.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            try
            {
                File.AppendAllText(Path.Combine(DataPaths.LocalDir, "errors.log"), $"{DateTime.Now:s}  {args.Exception}\n\n");
            }
            catch
            {
                // nowhere to write it
            }
            args.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Closing the main window quits, even with the timer popout open (an update relies on it).
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var folder = new AppSettingsStore().Load().DataFolderPath;
            // Asked away from this thread, which has nothing to draw yet and would wait for itself.
            if (Task.Run(() => DataFolderReady.WaitAsync(folder, patient: false, give: TimeSpan.Zero)).GetAwaiter().GetResult())
                desktop.MainWindow = Open(desktop.Args);
            else
                desktop.MainWindow = new WaitingWindow(folder!, () =>
                {
                    desktop.MainWindow = Open(desktop.Args);
                    desktop.MainWindow.Show();
                });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static MainWindow Open(string[]? args)
    {
        var window = new MainWindow();
        // Started at login with "keep running in the background" on, or with widgets set to open at
        // startup: straight to the menu bar, with just the widgets showing.
        var startup = new AppSettingsStore().Load();
        var widgetsAtStartup = startup.TaskWidget.ShowAtStartup || startup.TimerWidget.ShowAtStartup;
        if (args?.Contains(MacPlatform.TrayArgument) == true && (startup.KeepRunningWhenClosed || widgetsAtStartup))
            window.StartInTray();
        window.Opened += (_, _) => window.OpenStartupWidgets();
        return window;
    }
}
