using Avalonia;
using Avalonia.Headless;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Views;
using SkiaSharp;
using System.IO;

namespace FesticalDoomsday.Client.Tests;

[Collection("UiTests")]
public sealed class GoldenImageTests
{
    /// <summary>Entry point whose app enables Skia headless drawing, which CaptureRenderedFrame requires.</summary>
    private static class GoldenEntryPoint
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<FesticalDoomsday.Client.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InventoryGolden(bool persian)
    {
        AssertGolden("inventory", persian, account =>
            new InventoryWindow(account));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BagGolden(bool persian)
    {
        AssertGolden("bag", persian, account =>
            new BagWindow(account));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TransportGolden(bool persian)
    {
        AssertGolden("transport", persian, account =>
        {
            var window = new TransportWindow(account);
            window.ApplyInfo(new TransportSnapshot
            {
                Known = true,
                Connected = true,
                Level = 20,
                Food = 5000,
                Wood = 3000,
                Steel = 2000,
                Oil = 1000,
                PerSend = 100,
                DailySupply = 500,
                TaxPermille = 80
            });
            return window;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoFarmGolden(bool persian)
    {
        AssertGolden("auto-farm", persian, account =>
        {
            account.AutoFarm.HumanSimulate = true;
            account.AutoFarm.DeveloperMode = true;
            account.AutoFarm.Slots[0].TroopCount = 250;
            return new AutoFarmWindow(account);
        });
    }

    private static void AssertGolden(
        string name,
        bool persian,
        Func<AccountSession, Avalonia.Controls.Window> createWindow)
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(GoldenEntryPoint),
            AvaloniaTestIsolationLevel.PerTest);

        Exception? failure = null;
        var completed = new ManualResetEventSlim(false);
        session.Dispatch(() =>
        {
          try
          {
            Localizer.Instance.SetLanguage(persian);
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
            var window = createWindow(account);
            window.Show();
            // App startup (MainWindow construction) runs async on the session
            // thread and can reset the language after our first SetLanguage;
            // re-apply it now that the window exists.
            Localizer.Instance.SetLanguage(persian);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var actual = new MemoryStream();
            frame!.Save(actual);
            actual.Position = 0;

            var goldenDirectory = FindGoldenDirectory();
            Directory.CreateDirectory(goldenDirectory);
            var language = persian ? "fa" : "en";
            var goldenPath = Path.Combine(goldenDirectory, $"{name}-{language}.png");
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

            ComparePng(goldenPath, actual);
            window.Close();
          }
          catch (Exception exception)
          {
            // The headless dispatcher does not propagate callback exceptions:
            // surface them here so a broken render/missing golden fails loudly
            // instead of passing vacuously.
            failure = exception;
          }
          finally
          {
            completed.Set();
          }
        }, CancellationToken.None);
        // Dispatch can return before the callback finishes on this runner;
        // wait for it explicitly while the session is still alive.
        Assert.True(completed.Wait(TimeSpan.FromSeconds(30)), "Golden callback did not run within 30s.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal static string FindGoldenDirectory()
    {
        var roots = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            var directory = new DirectoryInfo(root);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName,
                        "FesticalDoomsdayClient.sln")))
                {
                    return Path.Combine(
                        directory.FullName,
                        "tests",
                        "FesticalDoomsday.Client.Tests",
                        "GoldenImages");
                }
                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            "Could not locate the repository root from the test working directory.");
    }

    internal static void ComparePng(string expectedPath, Stream actualStream)
    {
        using var expected = SKBitmap.Decode(expectedPath);
        using var actual = SKBitmap.Decode(actualStream);

        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.True(
            expected.Width == actual.Width &&
            expected.Height == actual.Height,
            $"Golden size mismatch: expected {expected.Width}x{expected.Height}, " +
            $"actual {actual.Width}x{actual.Height}");

        var differingPixels = 0;
        var totalChannelDifference = 0L;
        const int channelTolerance = 2;
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                var left = expected.GetPixel(x, y);
                var right = actual.GetPixel(x, y);
                var difference =
                    Math.Abs(left.Red - right.Red) +
                    Math.Abs(left.Green - right.Green) +
                    Math.Abs(left.Blue - right.Blue) +
                    Math.Abs(left.Alpha - right.Alpha);
                if (difference > channelTolerance * 4)
                {
                    differingPixels++;
                    totalChannelDifference += difference;
                }
            }
        }

        var allowedDifferentPixels =
            (int)(expected.Width * expected.Height * 0.001);
        Assert.True(
            differingPixels <= allowedDifferentPixels,
            $"Golden mismatch: {differingPixels} pixels differ " +
            $"(allowed {allowedDifferentPixels}), channel difference {totalChannelDifference}.");
    }
}
