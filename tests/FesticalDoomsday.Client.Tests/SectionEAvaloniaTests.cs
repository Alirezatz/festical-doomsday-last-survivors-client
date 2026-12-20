using Avalonia;
using System.Collections;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Section E (Avalonia frontend) regression tests: account windows must not
/// outlive their account, notifications raised off the UI thread must not
/// touch controls on that thread, and the global switch windows must stay
/// single-instance like every other child window.
/// </summary>
[Collection("UiTests")]
public class SectionEAvaloniaTests
{

    /// <summary>Same Skia headless entry point as GoldenImageTests: sessions
    /// started from the real Program (platform-detect) leave a FontManager
    /// without system fonts behind, breaking later golden/smoke sessions in
    /// the same process (pixel diffs / fonts:SystemFonts KeyNotFound).</summary>
    private static class SectionEEntryPoint
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<FesticalDoomsday.Client.App>()
                .UseSkia()
                .UseHeadless(new Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
    // session.Dispatch can return before the callback finishes on this
    // runner and callback exceptions are not propagated (same pattern as
    // GoldenImageTests.AssertGolden), so wait explicitly and surface failures.
    private static void RunOnUi(Action action)
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(SectionEEntryPoint), AvaloniaTestIsolationLevel.PerTest);
        Exception? failure = null;
        var completed = new ManualResetEventSlim(false);
        session.Dispatch(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally { completed.Set(); }
        }, CancellationToken.None);
        Assert.True(completed.Wait(TimeSpan.FromSeconds(30)), "UI callback did not run within 30s.");
        Assert.True(failure is null, failure?.ToString());
    }

    private static object? GetPrivate(object target, string member) =>
        target.GetType().GetField(member, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(target)
            ?? target.GetType().GetProperty(member, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(target);

    private static void InvokePrivate(object target, string method, params object[] args) =>
        target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(target, args);

    private static Button TagButton(AccountSession account) => new() { Tag = account };

    private static MainWindow CreateMainWindowWithAccount(out AccountSession account, out string directory)
    {
        directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var registryPath = Path.Combine(directory, "accounts.json");
        var window = new MainWindow(registryPath, false);
        account = new AccountSession(Path.Combine(directory, "account.json"));
        var accounts = (ObservableCollection<AccountSession>)GetPrivate(window, "_accounts")!;
        accounts.Add(account);
        return window;
    }

    private static void CleanupMainWindow(MainWindow window, string directory)
    {
        try { if (window.IsVisible) window.Close(); } catch { }
        try { Directory.Delete(directory, recursive: true); } catch { }
    }

    [Fact]
    public void MainWindow_ShowsConfiguredGameVersionBesideClientVersion()
    {
        RunOnUi(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var window = new MainWindow(Path.Combine(directory, "accounts.json"), false);
            try
            {
                Assert.Equal(
                    $"Game v{GpcLogin.GameVersion}",
                    window.FindControl<TextBlock>("GameVersionBadgeText")?.Text);
                window.ApplyLanguage(true);
                Assert.Equal(
                    $"بازی v{GpcLogin.GameVersion}",
                    window.FindControl<TextBlock>("GameVersionBadgeText")?.Text);
            }
            finally
            {
                window.Close();
                CleanupMainWindow(window, directory);
            }
        });
    }

    [Fact]
    public void CloseWindowsForAccount_ClosesGrowUpWindow()
    {
        RunOnUi(() =>
        {
            var main = CreateMainWindowWithAccount(out var account, out var directory);
            try
            {
                main.Show();
                InvokePrivate(main, "GrowUp_Click", TagButton(account), new RoutedEventArgs());
                var growUp = (GrowUpWindow)GetPrivate(main, "_growUpWindow")!;
                Assert.NotNull(growUp);
                Assert.True(growUp.IsVisible);
                var closed = false;
                growUp.Closed += (_, _) => closed = true;

                InvokePrivate(main, "CloseWindowsForAccount", account);

                Assert.True(closed, "GrowUP window stayed open after its account was closed/removed.");
                Assert.Null(GetPrivate(main, "_growUpWindow"));
            }
            finally { CleanupMainWindow(main, directory); }
        });
    }

    [Fact]
    public void CloseWindowsForAccount_ClosesRefineryWindow()
    {
        RunOnUi(() =>
        {
            var main = CreateMainWindowWithAccount(out var account, out var directory);
            try
            {
                account.SetRefineryBuilding(true, true);
                main.Show();
                // The per-card Refinery button is gone (the toolbar Auto
                // Refinery toggle owns the automation now), so register the
                // window directly the way the close path expects it.
                var refinery = new RefineryWindow(account);
                typeof(MainWindow)
                    .GetField("_refineryWindow", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(main, refinery);
                refinery.Show(main);
                Assert.True(refinery.IsVisible);
                var closed = false;
                refinery.Closed += (_, _) => closed = true;

                InvokePrivate(main, "CloseWindowsForAccount", account);

                Assert.True(closed, "Refinery window stayed open after its account was closed/removed.");
                Assert.Null(GetPrivate(main, "_refineryWindow"));
            }
            finally { CleanupMainWindow(main, directory); }
        });
    }

    [Fact]
    public void CloseWindowsForAccount_ClosesAccountStatsWindow()
    {
        RunOnUi(() =>
        {
            var main = CreateMainWindowWithAccount(out var account, out var directory);
            try
            {
                main.Show();
                InvokePrivate(main, "AccountStats_Click", TagButton(account), new RoutedEventArgs());
                var windows = (IDictionary)GetPrivate(main, "_accountStatsWindows")!;
                Assert.Single(windows);
                var stats = (AccountStatsWindow)windows.Values.Cast<object>().First();
                Assert.True(stats.IsVisible);
                var closed = false;
                stats.Closed += (_, _) => closed = true;

                InvokePrivate(main, "CloseWindowsForAccount", account);

                Assert.True(closed, "Account stats window stayed open after its account was closed/removed.");
                Assert.Empty(windows);
            }
            finally { CleanupMainWindow(main, directory); }
        });
    }

    [Fact]
    public void MainWindowClose_ClosesChildWindows()
    {
        RunOnUi(() =>
        {
            var main = CreateMainWindowWithAccount(out var account, out var directory);
            try
            {
                main.Show();
                InvokePrivate(main, "Transport_Click", TagButton(account), new RoutedEventArgs());
                var transport = (TransportWindow)GetPrivate(main, "_transportWindow")!;
                Assert.NotNull(transport);
                Assert.True(transport.IsVisible);
                var closed = false;
                transport.Closed += (_, _) => closed = true;

                main.Close();

                Assert.True(closed, "Transport window stayed open after the main window closed.");
            }
            finally { CleanupMainWindow(main, directory); }
        });
    }

    [Fact]
    public void LanguageChanged_OffUiThread_DoesNotTouchControlsOffThread()
    {
        RunOnUi(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var account = new AccountSession("account.json");
            var window = new BagWindow(account);
            window.Show();
            try
            {
                Assert.Equal(Avalonia.Media.FlowDirection.LeftToRight, window.FlowDirection);
                Exception? failure = null;
                var thread = new Thread(() =>
                {
                    try { Localizer.Instance.SetLanguage(true); }
                    catch (Exception ex) { failure = ex; }
                });
                thread.Start();
                thread.Join();

                Assert.Null(failure);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (window.FlowDirection != Avalonia.Media.FlowDirection.RightToLeft &&
                       DateTime.UtcNow < deadline)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }

                Assert.Equal(Avalonia.Media.FlowDirection.RightToLeft, window.FlowDirection);
            }
            finally
            {
                Localizer.Instance.SetLanguage(false);
                window.Close();
            }
        });
    }

    [Fact]
    public void TransportWindow_AccountDisconnectOffUiThread_DoesNotTouchControlsOffThread()
    {
        RunOnUi(() =>
        {
            var account = new AccountSession("account.json") { IsConnected = true };
            var window = new TransportWindow(account);
            window.Show();
            try
            {
                Exception? failure = null;
                var thread = new Thread(() =>
                {
                    try { account.IsConnected = false; }
                    catch (Exception ex) { failure = ex; }
                });
                thread.Start();
                thread.Join();

                Assert.Null(failure);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (window.LevelText.Text != "—" && DateTime.UtcNow < deadline)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }

                Assert.Equal("—", window.LevelText.Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void AutoCollectRewards_OpeningTwice_KeepsSingleWindow()
    {
        RunOnUi(() =>
        {
            var main = CreateMainWindowWithAccount(out _, out var directory);
            try
            {
                main.Show();
                InvokePrivate(main, "AutoCollectRewards_Click", new Button(), new RoutedEventArgs());
                var first = GetPrivate(main, "_autoCollectRewardsWindow") as AutoCollectRewardsWindow;
                Assert.NotNull(first);
                InvokePrivate(main, "AutoCollectRewards_Click", new Button(), new RoutedEventArgs());
                var second = GetPrivate(main, "_autoCollectRewardsWindow") as AutoCollectRewardsWindow;
                Assert.Same(first, second);
                Assert.True(first!.IsVisible);
                first.Close();
                Assert.Null(GetPrivate(main, "_autoCollectRewardsWindow"));
            }
            finally { CleanupMainWindow(main, directory); }
        });
    }

    [Fact]
    public void AutoFarmWindow_AccountChangeOffUiThread_DoesNotTouchControlsOffThread()
    {
        RunOnUi(() =>
        {
            var account = new AccountSession("account.json");
            var window = new AutoFarmWindow(account);
            window.Show();
            try
            {
                Exception? failure = null;
                var thread = new Thread(() =>
                {
                    try { account.IsConnected = true; }
                    catch (Exception ex) { failure = ex; }
                });
                thread.Start();
                thread.Join();

                Assert.Null(failure);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LanguagePicker_DrawsTheFlagOfEveryLanguage()
    {
        RunOnUi(() =>
        {
            foreach (var language in Localizer.Instance.Languages)
                Assert.NotNull(LanguageFlagConverter.Flag(language.Flag));

            var window = new MainWindow(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json"), false);
            window.Show();
            try
            {
                var picker = window.FindControl<ComboBox>("LanguagePicker")!;
                picker.IsDropDownOpen = true;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();

                var images = Avalonia.VisualTree.VisualExtensions
                    .GetVisualDescendants(picker).OfType<Image>().ToList();
                Assert.NotEmpty(images);
                Assert.All(images, image => Assert.NotNull(image.Source));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LocExtension_NullKey_ConverterDoesNotThrow()
    {
        RunOnUi(() =>
        {
            var extension = new LocExtension { Key = null! };
            var binding = (Avalonia.Data.Binding)extension.ProvideValue(null!);
            var converter = binding.Converter!;
            var result = converter.Convert(true, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(string.Empty, result);
        });
    }
}
