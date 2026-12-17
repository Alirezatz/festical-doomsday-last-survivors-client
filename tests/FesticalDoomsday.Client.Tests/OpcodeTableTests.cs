using System.IO;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

public class OpcodeTableTests
{
    [Fact]
    public void Load_MissingJsonUsesCompiledDefaults()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        var warnings = new List<string>();

        var result = OpcodeTable.Load(
            path,
            new Dictionary<int, string> { [1] = "compiled" },
            Opcodes.CompiledClientVersion,
            warnings.Add);

        Assert.False(result.LoadedRuntimeData);
        Assert.Equal("1.64.0", result.ClientVersion);
        Assert.Equal("compiled", result.Names[1]);
        Assert.Equal("MissingRuntimeData", Assert.Single(warnings));
    }

    [Fact]
    public async Task Load_ValidJsonUsesRuntimeTable()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        var writer = new OpcodeJsonWriter();
        var write = await writer.WriteAsync(
            path,
            "1.65.0",
            new Dictionary<int, string> { [0x1001] = "KMsgExample" });

        var result = OpcodeTable.Load(path, new Dictionary<int, string>(), "1.64.0");

        Assert.True(write.Succeeded);
        Assert.True(result.LoadedRuntimeData);
        Assert.Equal("1.65.0", result.ClientVersion);
        Assert.Equal("KMsgExample", result.Names[0x1001]);
    }

    [Fact]
    public void Load_MalformedJsonFallsBackWithoutThrowing()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        File.WriteAllText(path, "// client-version: 1.2.0\n{not json");

        var result = OpcodeTable.Load(
            path,
            new Dictionary<int, string> { [7] = "compiled" },
            "1.0.0");

        Assert.False(result.LoadedRuntimeData);
        Assert.Equal("compiled", result.Names[7]);
        Assert.Equal("InvalidRuntimeData", result.WarningCode);
    }

    [Fact]
    public async Task Load_NewRuntimeVersionWarnsButStillLoads()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        await new OpcodeJsonWriter().WriteAsync(
            path,
            "1.1.0",
            new Dictionary<int, string> { [8] = "runtime" });
        var warnings = new List<string>();

        var result = OpcodeTable.Load(
            path,
            new Dictionary<int, string> { [8] = "compiled" },
            "1.0.0",
            warnings.Add);

        Assert.True(result.LoadedRuntimeData);
        Assert.Equal("runtime", result.Names[8]);
        Assert.Equal("RuntimeOpcodeVersionDiffersFromCompiledFallback", Assert.Single(warnings));
    }

    [Fact]
    public async Task Load_OlderRuntimeVersionFallsBack()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        await new OpcodeJsonWriter().WriteAsync(
            path,
            "1.0.0",
            new Dictionary<int, string> { [8] = "runtime" });

        var result = OpcodeTable.Load(
            path,
            new Dictionary<int, string> { [8] = "compiled" },
            "1.1.0");

        Assert.False(result.LoadedRuntimeData);
        Assert.Equal("compiled", result.Names[8]);
        Assert.Equal("RuntimeDataOlderThanCompiled", result.WarningCode);
    }

    [Fact]
    public async Task Writer_IsDeterministicAndKeepsTimestampedBackup()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        var writer = new OpcodeJsonWriter();
        var firstTable = new Dictionary<int, string>
        {
            [0x1002] = "Second",
            [0x1001] = "First"
        };
        var secondTable = new Dictionary<int, string>
        {
            [0x1001] = "First",
            [0x1002] = "Second"
        };

        var firstWrite = await writer.WriteAsync(path, "1.2.0", firstTable);
        var firstContent = await File.ReadAllTextAsync(path);
        var secondWrite = await writer.WriteAsync(path, "1.2.0", secondTable);
        var secondContent = await File.ReadAllTextAsync(path);

        Assert.True(firstWrite.Succeeded);
        Assert.True(secondWrite.Succeeded);
        Assert.Equal(firstContent, secondContent);
        Assert.NotNull(secondWrite.Value?.BackupPath);
        Assert.True(File.Exists(secondWrite.Value!.BackupPath));
        Assert.StartsWith("// client-version: 1.2.0\n", secondContent);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsOpcodeTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
