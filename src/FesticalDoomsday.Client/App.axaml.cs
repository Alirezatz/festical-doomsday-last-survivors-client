using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client;

/// <summary>The Avalonia application: it owns the palette, the styles and the window.</summary>
public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;

            if (OperatingSystem.IsWindows() && !Program.IsWebView2RuntimeInstalled())
            {
                mainWindow.Opened += async (_, _) =>
                {
                    var forceInstall = Environment.GetCommandLineArgs().Any(arg =>
                        string.Equals(arg, "--install-webview2", StringComparison.OrdinalIgnoreCase));
                    var installWindow = new WebView2InstallWindow(forceInstall);
                    await installWindow.ShowDialog(mainWindow);
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
