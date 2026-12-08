using System.IO;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// The dumper resolution order: bundled copy in the "App Data" folder next
/// to the app first, then the per-user cache, and only then — after asking
/// the user — a download from GitHub.
/// </summary>
public class Il2CppDumperRunnerTests
{
    private static GameClientArtifacts FakeClient(string directory) => new(
        directory,
        Path.Combine(directory, "GameAssembly.dll"),
        Path.Combine(directory, "global-metadata.dat"),
        directory,
        []);

    [Fact]
    public void BundledDirectoryFor_IsAppDataNextToExecutable()
    {
        var path = Il2CppDumperRunner.BundledDirectoryFor(Path.Combine("base", "app"));
        Assert.Equal(Path.Combine("base", "app", "App Data", "Il2CppDumper"), path);
    }

    [Fact]
    public async Task BundledExecutable_IsUsedWithoutAskingToDownload()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var bundled = Path.Combine(root, "App Data", "Il2CppDumper");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(bundled);
        Directory.CreateDirectory(cache);
        try
        {
            // A real (tiny, fast-exiting) executable stands in for the dumper:
            // the point is that the bundled path is picked, never the prompt.
            var systemCmd = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            File.Copy(systemCmd, Path.Combine(bundled, "Il2CppDumper.exe"));

            var confirmCalls = 0;
            var runner = new Il2CppDumperRunner(
                (_, _) =>
                {
                    confirmCalls++;
                    return Task.FromResult(false);
                },
                bundled,
                cache);

            var result = await runner.GenerateDumpAsync(FakeClient(root));

            Assert.Equal(0, confirmCalls);
            // The stand-in executable ran (and failed the dump), which proves
            // it was selected instead of the missing/download paths.
            Assert.False(result.Succeeded);
            Assert.NotEqual("DumperNotFound", result.Error?.Code);
            Assert.NotEqual("DumperDownloadDeclined", result.Error?.Code);
            Assert.True(File.Exists(Path.Combine(bundled, "config.json")),
                "The runner must write its config next to the bundled executable.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingEverywhere_WithoutCallbackFailsWithGuidance()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var runner = new Il2CppDumperRunner(
                downloadConfirmation: null,
                bundledDirectory: Path.Combine(root, "App Data", "Il2CppDumper"),
                cacheDirectory: Path.Combine(root, "cache"));

            var result = await runner.GenerateDumpAsync(FakeClient(root));

            Assert.False(result.Succeeded);
            Assert.Equal("DumperNotFound", result.Error?.Code);
            Assert.Contains("App Data", result.Error?.Message ?? string.Empty);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingEverywhere_DeclinedDownloadFailsCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var messages = new List<string>();
            var runner = new Il2CppDumperRunner(
                (message, _) =>
                {
                    messages.Add(message);
                    return Task.FromResult(false);
                },
                Path.Combine(root, "App Data", "Il2CppDumper"),
                Path.Combine(root, "cache"));

            var result = await runner.GenerateDumpAsync(FakeClient(root));

            Assert.False(result.Succeeded);
            Assert.Equal("DumperDownloadDeclined", result.Error?.Code);
            var prompt = Assert.Single(messages);
            Assert.Contains("GitHub", prompt);
            Assert.Contains("App Data", prompt);
            // Nothing was downloaded or created in the bundled folder.
            Assert.False(File.Exists(Path.Combine(
                root, "App Data", "Il2CppDumper", "Il2CppDumper.exe")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
