using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Wpf;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfApp = FesticalDoomsday.Client.Wpf.App;

namespace FesticalDoomsday.Client.Tests;

[Collection("UiTests")]
public class WpfWindowSmokeTests
{
    [Fact]
    public void WpfGoldenImages()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // WPF allows one Application per AppDomain: reuse it if an
                // earlier UI test already created it.
                var app = System.Windows.Application.Current as WpfApp;
                if (app is null)
                {
                    app = new WpfApp();
                    app.InitializeComponent();
                    app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                }

                // Deterministic language capture: Localizer remembers the
                // first SynchronizationContext it sees (possibly a previous
                // UI test's dead dispatcher), which can turn the fa pass
                // into a posted, not-yet-applied language change and render
                // mixed-language goldens depending on test order. Clearing
                // the capture lets this thread's context take over so
                // SetLanguage below applies inline on this thread.
                typeof(FesticalDoomsday.Client.Services.Localizer)
                    .GetField("_uiContext", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.SetValue(FesticalDoomsday.Client.Services.Localizer.Instance, null);

                foreach (var persian in new[] { false, true })
                {
                    Localizer.Instance.SetLanguage(persian);
                    var language = persian ? "fa" : "en";

                    var account = new AccountSession("golden-account.json")
                    {
                        IsConnected = true
                    };
                    account.SetPlayerBase(
                        "Golden Commander",
                        level: 25,
                        might: 123456,
                        food: 5000,
                        wood: 3000,
                        steel: 2000,
                        oil: 1000);

                    AssertWpfGolden(
                        $"wpf-inventory-{language}",
                        new InventoryWindow(account));
                    AssertWpfGolden(
                        $"wpf-bag-{language}",
                        new BagWindow(account, (_, _, _) => { }));

                    var transport = new TransportWindow(
                        account,
                        _ => true,
                        (_, _, _) => true);
                    AssertWpfGolden(
                        $"wpf-transport-{language}",
                        transport);

                    account.AutoFarm.HumanSimulate = true;
                    account.AutoFarm.DeveloperMode = true;
                    account.AutoFarm.Slots[0].TroopCount = 250;
                    AssertWpfGolden(
                        $"wpf-auto-farm-{language}",
                        new AutoFarmWindow(account));
                }

                Localizer.Instance.SetLanguage(false);
                // Close the StartupUri MainWindow so it unsubscribes from
                // Localizer.LanguageChanged and cannot leak into later UI
                // tests running on other threads. Do not Shutdown the app:
                // WPF allows only one Application per AppDomain, and later
                // UI tests reuse this instance. The MainWindow may be owned
                // by an earlier UI test's (now dead) thread; touching it
                // then throws — that window is already gone with its thread.
                try { app.MainWindow?.Close(); }
                catch (InvalidOperationException) { }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                // Even on failure: detach the StartupUri MainWindow so its
                // LanguageChanged subscription cannot leak into later tests.
                try { System.Windows.Application.Current?.MainWindow?.Close(); }
                catch (Exception) { /* test already failed; keep the original error */ }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        // Background + bounded join: a hung render (observed spinning at 100%
        // of one core in the Persian pass) must fail fast instead of burning
        // the runner forever and blocking process exit.
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(90)))
        {
            throw new Xunit.Sdk.XunitException(
                "WPF golden rendering hung for over 90 seconds; the stuck render thread was abandoned.");
        }

        if (failure is not null)
            throw new Xunit.Sdk.XunitException(
                $"WPF golden test failed: {failure}");
    }

    private static void AssertWpfGolden(
        string name,
        System.Windows.Window window)
    {
        window.Show();
        window.Dispatcher.Invoke(
            () => { },
            DispatcherPriority.Loaded);
        window.Dispatcher.Invoke(
            () => { },
            DispatcherPriority.Render);
        window.UpdateLayout();

        var pixelWidth = (int)Math.Max(
            1,
            double.IsNaN(window.ActualWidth) ? window.Width : window.ActualWidth);
        var pixelHeight = (int)Math.Max(
            1,
            double.IsNaN(window.ActualHeight) ? window.Height : window.ActualHeight);
        var render = new RenderTargetBitmap(
            pixelWidth,
            pixelHeight,
            96,
            96,
            PixelFormats.Pbgra32);
        render.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(render));
        var actual = new MemoryStream();
        encoder.Save(actual);
        actual.Position = 0;

        var goldenDirectory = GoldenImageTests.FindGoldenDirectory();
        Directory.CreateDirectory(goldenDirectory);
        var goldenPath = Path.Combine(goldenDirectory, $"{name}.png");
        var updateGoldens = string.Equals(
            Environment.GetEnvironmentVariable("UPDATE_GOLDENS"),
            "1",
            StringComparison.Ordinal);

        if (updateGoldens)
        {
            using var output = File.Create(goldenPath);
            actual.CopyTo(output);
            window.Close();
            return;
        }

        if (!File.Exists(goldenPath))
            throw new Xunit.Sdk.XunitException(
                $"Missing golden screenshot: {goldenPath}. Run with UPDATE_GOLDENS=1.");

        GoldenImageTests.ComparePng(goldenPath, actual);
        window.Close();
    }
}
