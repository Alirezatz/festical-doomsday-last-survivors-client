using Avalonia;
using System.IO;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Regression test for the "stuck at Comparing client versions…" bug: the
/// final progress report queued just before the service returned was applied
/// by Avalonia after Update_Click had already written the final status,
/// overwriting "Already up to date" forever. The window now drops progress
/// reports delivered after completion; this test locks that ordering in by
/// draining the dispatcher after the update finishes and asserting the
/// final status survives.
/// </summary>
[Collection("UiTests")]
public class UpdateOpcodesProgressTests
{

    /// <summary>Same Skia headless entry point as GoldenImageTests: sessions
    /// started from the real Program (platform-detect) leave a FontManager
    /// without system fonts behind, breaking later golden sessions in the
    /// same process (pixel diffs).</summary>
    private static class ProgressEntryPoint
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<FesticalDoomsday.Client.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
    [Fact]
    public void Update_UpToDate_FinalStatusSurvivesLateProgressReports()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(ProgressEntryPoint),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            UpdateOpcodesWindow? window = null;
            try
            {
                Localizer.Instance.SetLanguage(false);
                var gameRoot = CreateGameInstall(directory);
                // "Up to date" now also requires the protocol layout file to
                // exist next to the opcode table (it is regenerated when
                // missing); simulate an installed, current pair of files.
                File.WriteAllText(Path.Combine(directory, "protocol-layout.json"), "{}");
                var dumper = new FakeDumperRunner();
                var service = new OpcodesUpdateService(
                    new GameClientLocator(),
                    new ClientVersionDetector(),
                    new Il2CppDumperOpcodeSource(),
                    new OpcodeJsonWriter(),
                    Path.Combine(directory, "opcodes.json"),
                    () => new OpcodeSnapshot("1.63.0",
                        new Dictionary<int, string> { [1] = "compiled" }),
                    dumper);

                window = new UpdateOpcodesWindow(
                    new OpcodeUpdateSettingsStore(Path.Combine(directory, "settings.json")),
                    service);
                window.Show();

                var pathBox = window.FindControl<TextBox>("GamePathTextBox");
                var statusText = window.FindControl<TextBlock>("StatusText");
                var detectedText = window.FindControl<TextBlock>("DetectedVersionText");
                var currentVersionText = window.FindControl<TextBlock>("CurrentVersionText");
                var updateButton = window.FindControl<Button>("UpdateButton");
                Assert.NotNull(pathBox);
                Assert.NotNull(statusText);
                Assert.NotNull(currentVersionText);
                Assert.NotNull(updateButton);
                pathBox!.Text = gameRoot;

                updateButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                // Pump the dispatcher until the async update finishes.
                for (var i = 0; i < 600; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (statusText!.Text?.StartsWith("Already up to date", StringComparison.Ordinal) == true)
                        break;
                    Thread.Sleep(10);
                }

                // Drain everything still queued: a late "Comparing…" report
                // must not overwrite the final status (the original bug).
                for (var i = 0; i < 50; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(5);
                }

                Assert.Equal("Already up to date (game v1.63.0)", statusText!.Text);
                Assert.Equal("v1.63.0", detectedText!.Text);
                Assert.Equal("v1.63.0", currentVersionText!.Text);
                Assert.True(updateButton.IsEnabled);
                Assert.False(dumper.Called, "Equal versions must not run Il2CppDumper.");
                Assert.False(File.Exists(Path.Combine(directory, "opcodes.json")),
                    "An up-to-date table must not be rewritten.");
            }
            finally
            {
                window?.Close();
                Localizer.Instance.SetLanguage(false);
                Directory.Delete(directory, recursive: true);
            }
        }, CancellationToken.None);
    }

    [Fact]
    public void UpdatedResult_ShowsRestartRequirementAndBothVersions()
    {
        using var session = HeadlessUnitTestSession.StartNew(
            typeof(ProgressEntryPoint),
            AvaloniaTestIsolationLevel.PerTest);

        session.Dispatch(() =>
        {
            Localizer.Instance.SetLanguage(false);
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            UpdateOpcodesWindow? window = null;
            try
            {
                var service = new OpcodesUpdateService(
                    new GameClientLocator(),
                    new ClientVersionDetector(),
                    new Il2CppDumperOpcodeSource(),
                    new OpcodeJsonWriter(),
                    Path.Combine(directory, "opcodes.json"),
                    () => new OpcodeSnapshot("1.62.0",
                        new Dictionary<int, string> { [1] = "compiled" }),
                    new FakeDumperRunner());
                window = new UpdateOpcodesWindow(
                    new OpcodeUpdateSettingsStore(Path.Combine(directory, "settings.json")),
                    service);
                window.Show();

                window.ApplyUpdateResult(new OpcodeUpdateResult(
                    OpcodeUpdateStatus.Updated,
                    new ClientVersionInfo("1.63.0", "fingerprint", "test"),
                    "1.62.0",
                    Added: 1,
                    Changes: [new OpcodeChange(1, "OldName", "NewName")],
                    LayoutMessageCount: 2));

                Assert.Equal("v1.63.0", window.FindControl<TextBlock>("DetectedVersionText")!.Text);
                Assert.Equal("v1.63.0", window.FindControl<TextBlock>("CurrentVersionText")!.Text);
                Assert.Contains("Update completed successfully", window.FindControl<TextBlock>("StatusText")!.Text);
                Assert.Contains("Restart the app", window.FindControl<TextBlock>("StatusText")!.Text);
                Assert.Equal("Restart required", window.FindControl<Button>("UpdateButton")!.Content);
                Assert.False(window.FindControl<Button>("UpdateButton")!.IsEnabled);
                Assert.Equal("Close", window.FindControl<Button>("CancelButton")!.Content);
                Assert.True(window.FindControl<Expander>("ChangesExpander")!.IsExpanded);
            }
            finally
            {
                window?.Close();
                Localizer.Instance.SetLanguage(false);
                Directory.Delete(directory, recursive: true);
            }
        }, CancellationToken.None);
    }

    private static string CreateGameInstall(string directory)
    {
        var root = Path.Combine(directory, "Doomsday");
        var data = Path.Combine(root, "Doomsday_Data");
        var metadata = Path.Combine(data, "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadata);
        File.WriteAllText(Path.Combine(root, "GameAssembly.dll"), "fixture");
        File.WriteAllText(
            Path.Combine(metadata, "global-metadata.dat"), "metadata fixture");
        File.WriteAllText(
            Path.Combine(data, "globalgamemanagers"),
            "2022.3.62f2 Doomsday_Steam 1.63.0");
        return root;
    }

    private sealed class FakeDumperRunner : IIl2CppDumperRunner
    {
        public bool Called { get; private set; }

        public Task<OperationResult<Il2CppDumpWorkspace>> GenerateDumpAsync(
            GameClientArtifacts client,
            IProgress<OpcodeUpdateProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Called = true;
            return Task.FromResult(OperationResult<Il2CppDumpWorkspace>.Failure(
                "UnexpectedDump", "The dumper must not run when versions match."));
        }

        public OperationResult<bool> CleanupDump(Il2CppDumpWorkspace workspace) =>
            OperationResult<bool>.Success(true);
    }
}
