using System.IO;
using System.Text;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

public class OpcodesUpdateServiceTests
{
    [Fact]
    public async Task LocatorAndDetector_FindIl2CppArtifactsAndReleaseVersion()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");

        var located = await new GameClientLocator().LocateAsync(game.Root);
        Assert.True(located.Succeeded);

        var detected = await new ClientVersionDetector().DetectAsync(located.Value!);

        Assert.True(detected.Succeeded);
        Assert.Equal("1.63.0", detected.Value!.Version);
        Assert.Equal("globalgamemanagers", detected.Value.Source);
        Assert.Equal(64, detected.Value.Fingerprint.Length);
    }

    [Fact]
    public async Task Update_WithoutDumpRunsDumperAndCleansTemporaryFiles()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        var destination = Path.Combine(
            Path.GetDirectoryName(game.Root)!, "outside", "opcodes.json");
        var workspace = Path.Combine(
            Path.GetTempPath(), "FesticalDoomsday", $"il2cpp-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var dumpPath = Path.Combine(workspace, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, BuildFakeDump());
        var dumper = new FakeDumperRunner(workspace, dumpPath);
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("unknown", new Dictionary<int, string> { [1] = "compiled" }),
            dumper);

        var result = await service.UpdateAsync(new OpcodeUpdateRequest(game.Root));

        Assert.Equal(OpcodeUpdateStatus.Updated, result.Status);
        Assert.Equal("1.63.0", result.Client?.Version);
        Assert.Equal(ProtocolBindings.All.Count + 1, result.Added);
        Assert.Equal(1, result.Removed);
        Assert.True(result.LayoutMessageCount >= ProtocolLayoutRegistry.ConnectionFields.Count);
        Assert.True(dumper.Cleaned);
        Assert.False(Directory.Exists(workspace));
        Assert.True(File.Exists(destination));
        Assert.True(File.Exists(ProtocolLayoutJsonWriter.LayoutPathFor(destination)),
            "The protocol layout must be written next to the opcode table.");
    }

    [Fact]
    public async Task Update_BindingDriftRefusesToInstallAnything()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Drop one load-bearing binding (CityUpgradeRequest) from MsgType.
            var dumpPath = Path.Combine(directory, "dump.cs");
            await File.WriteAllTextAsync(dumpPath, BuildFakeDump(omitMsgTypeName: "KMsgCl2GscityUpgradeBuidlingRequest"));
            var destination = Path.Combine(directory, "opcodes.json");
            var service = new OpcodesUpdateService(
                new GameClientLocator(),
                new ClientVersionDetector(),
                new Il2CppDumperOpcodeSource(),
                new OpcodeJsonWriter(),
                destination,
                () => new OpcodeSnapshot("unknown", new Dictionary<int, string>()));

            var result = await service.UpdateAsync(new OpcodeUpdateRequest(game.Root, dumpPath));

            Assert.Equal(OpcodeUpdateStatus.Failed, result.Status);
            Assert.Equal("ProtocolBindingMismatch", result.Error?.Code);
            Assert.False(File.Exists(destination));
            Assert.False(File.Exists(ProtocolLayoutJsonWriter.LayoutPathFor(destination)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Update_UpToDateButCatalogsMissing_RegeneratesTheClient()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        Directory.CreateDirectory(Path.Combine(
            game.Root, "Doomsday_Data", "StreamingAssets", "ab"));
        using var directory = new TemporaryDirectory();
        var destination = Path.Combine(directory.Path, "opcodes.json");
        // Layout present, catalogs absent: "up to date" must not short-circuit.
        await File.WriteAllTextAsync(
            ProtocolLayoutJsonWriter.LayoutPathFor(destination), "{}");
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, BuildFakeDump());
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("1.63.0", new Dictionary<int, string> { [1] = "compiled" }));

        var result = await service.UpdateAsync(new OpcodeUpdateRequest(game.Root, dumpPath));

        Assert.Equal(OpcodeUpdateStatus.Updated, result.Status);
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task Update_UpToDateWithAllRuntimeFiles_ShortCircuitsWithoutDump()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        using var directory = new TemporaryDirectory();
        var destination = Path.Combine(directory.Path, "opcodes.json");
        await File.WriteAllTextAsync(
            ProtocolLayoutJsonWriter.LayoutPathFor(destination), "{}");
        await File.WriteAllTextAsync(GpcLoginJsonWriter.DataPathFor(destination), "{}");
        foreach (var outputName in new[]
                 {
                     "edge_servers.json", "buff_catalog.json", "item_catalog.json",
                     "city_growth_catalog.json", "city_buildings.json",
                     "science_catalog.json", "alliance_tech_catalog.json",
                     "farm_catalog.json", "trading_post_levels.json",
                     "name_book.json", "bounty_catalog.json"
                 })
        {
            await File.WriteAllTextAsync(Path.Combine(directory.Path, outputName), "{}");
        }

        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("1.63.0", new Dictionary<int, string> { [1] = "compiled" }));

        // A nonexistent dump path proves the short-circuit runs no extraction.
        var result = await service.UpdateAsync(
            new OpcodeUpdateRequest(game.Root, Path.Combine(directory.Path, "missing-dump.cs")));

        Assert.Equal(OpcodeUpdateStatus.UpToDate, result.Status);
    }

    [Fact]
    public async Task LayoutSource_ExtractsConnectionFieldsAndEnums()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, BuildFakeDump());

        var result = await new Il2CppDumperLayoutSource().ExtractAsync(dumpPath);

        Assert.True(result.Succeeded, result.Error?.Message);
        var layout = result.Value!;
        Assert.Equal(99, layout.Messages["MsgLS2CLLoginReply"]["ErrorCode"]);
        Assert.Equal(3, layout.Messages["MsgCL2LSLoginRequest"]["Account"]);
        Assert.Equal(2, layout.Messages["NetAddress"]["Ip"]);
        Assert.Equal(1, layout.Enums["Protomsg.GuildGiftType"]["KGuildGiftTypeNormal"]);
        Assert.Equal(2, layout.Enums["IGG.Game.Data.Cache.Bag.BaseResType"]["Oil"]);
        Assert.Empty(ProtocolLayoutRegistry.Validate(layout));
        Assert.Empty(ProtocolLayoutRegistry.ValidateBindings(
            ProtocolBindings.All.ToDictionary(binding => (int)binding.CompiledValue, binding => binding.MsgTypeName)));
    }

    [Fact]
    public void ValidateBindings_AllowsRenumberingButNotRemoval()
    {
        // Every binding renumbered by +1: still valid, because Pack/FrameReader
        // translate by MsgType name at runtime.
        var renumbered = ProtocolBindings.All.ToDictionary(
            binding => (int)binding.CompiledValue + 1, binding => binding.MsgTypeName);
        Assert.Empty(ProtocolLayoutRegistry.ValidateBindings(renumbered));

        // One message renamed away: the update must fail loudly.
        var removed = renumbered.ToDictionary(pair => pair.Key, pair => pair.Value);
        removed.Remove(removed.Single(pair => pair.Value == "KMsgCl2GsloginRequest").Key);
        var problems = ProtocolLayoutRegistry.ValidateBindings(removed);
        Assert.Contains(problems, problem => problem.Contains("Login", StringComparison.Ordinal));
    }

    /// <summary>
    /// A minimal but complete dump: every registered MsgType binding plus the
    /// Protomsg classes/enums the layout registry validates, with the
    /// compiled-default field numbers.
    /// </summary>
    private static string BuildFakeDump(string? omitMsgTypeName = null)
    {
        var text = new StringBuilder();
        text.AppendLine("// Namespace: Msgtype");
        text.AppendLine("public enum MsgType");
        text.AppendLine("{");
        text.AppendLine("\tpublic int value__;");
        text.AppendLine("\tpublic const MsgType KMsgBegin = 0;");
        foreach (var binding in ProtocolBindings.All)
        {
            if (binding.MsgTypeName == omitMsgTypeName)
                continue;
            text.AppendLine($"\tpublic const MsgType {binding.MsgTypeName} = {binding.CompiledValue};");
        }

        text.AppendLine("\tpublic const MsgType KMsgServerTransfer = 1001;");
        text.AppendLine("}");

        text.AppendLine();
        text.AppendLine("// Namespace: Protomsg");
        var messages = ProtocolLayoutRegistry.ConnectionFields.Keys
            .Union(ProtocolLayoutRegistry.FollowedFields.Keys)
            .OrderBy(name => name, StringComparer.Ordinal);
        foreach (var message in messages)
        {
            text.AppendLine($"public sealed class {message}");
            text.AppendLine("{");
            var fields = ProtocolLayoutRegistry.ConnectionFields.TryGetValue(message, out var connection)
                ? connection
                : ProtocolLayoutRegistry.FollowedFields[message];
            foreach (var (field, number) in fields)
                text.AppendLine($"\tpublic const int {field}FieldNumber = {number};");
            text.AppendLine("}");
        }

        foreach (var (qualified, members) in ProtocolLayoutRegistry.FollowedEnums)
        {
            var split = qualified.LastIndexOf('.');
            var enumNamespace = qualified[..split];
            var enumName = qualified[(split + 1)..];
            if (enumNamespace != "Protomsg")
            {
                text.AppendLine();
                text.AppendLine($"// Namespace: {enumNamespace}");
            }

            text.AppendLine($"public enum {enumName}");
            text.AppendLine("{");
            text.AppendLine("\tpublic int value__;");
            foreach (var (member, value) in members)
                text.AppendLine($"\tpublic const {enumName} {member} = {value};");
            text.AppendLine("}");
            if (enumNamespace != "Protomsg")
                text.AppendLine("// Namespace: Protomsg");
        }

        return text.ToString();
    }

    [Fact]
    public async Task Update_CheckOnlyReportsOutOfDateWithoutCallingExtractor()
    {
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            Path.Combine(game.Root, "outside", "opcodes.json"),
            () => new OpcodeSnapshot("1.62.0", new Dictionary<int, string> { [1] = "compiled" }));

        var result = await service.UpdateAsync(
            new OpcodeUpdateRequest(game.Root, CheckOnly: true));

        Assert.Equal(OpcodeUpdateStatus.OutOfDate, result.Status);
        Assert.False(File.Exists(Path.Combine(game.Root, "outside", "opcodes.json")));
    }

    [Fact]
    public async Task Locator_ReportsMissingMetadataClearly()
    {
        using var game = new GameInstallFixture();
        Directory.CreateDirectory(game.Root);
        await File.WriteAllTextAsync(Path.Combine(game.Root, "GameAssembly.dll"), "test");
        Directory.CreateDirectory(Path.Combine(game.Root, "Doomsday_Data"));

        var result = await new GameClientLocator().LocateAsync(game.Root);

        Assert.False(result.Succeeded);
        Assert.Equal("MissingMetadata", result.Error?.Code);
        Assert.Contains("global-metadata.dat", result.Error?.Message);
    }

    [Fact]
    public async Task OpcodeSource_SelectsMsgtypeEnumAndSkipsBoundarySentinel()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, """
            // Namespace: Chatprotos
            public enum MsgType // TypeDefIndex: 1
            {
                public int value__;
                public const MsgType KMsgTypeNone = 0;
            }

            // Namespace: Msgtype
            public enum MsgType // TypeDefIndex: 2
            {
                public int value__;
                public const MsgType KMsgBegin = 0;
                public const MsgType KMsgServerTransfer = 1001;
                public const MsgType KMsgHexExample = 0x03EA;
            }
            """);

        var result = await new Il2CppDumperOpcodeSource().ExtractAsync(dumpPath);

        Assert.True(result.Succeeded, result.Error?.Message);
        Assert.Equal(2, result.Value!.Count);
        Assert.False(result.Value.ContainsKey(0));
        Assert.Equal("KMsgServerTransfer", result.Value[1001]);
        Assert.Equal("KMsgHexExample", result.Value[1002]);
    }

    [Fact]
    public async Task OpcodeSource_RejectsUnrecognizedEnumDeclarations()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, """
            // Namespace: Msgtype
            public enum MsgType
            {
                public int value__;
                public const MsgType KMsgBegin = 0;
                public const MsgType KMsgServerTransfer = UnknownValue;
            }
            """);

        var result = await new Il2CppDumperOpcodeSource().ExtractAsync(dumpPath);

        Assert.False(result.Succeeded);
        Assert.Equal("OpcodeParseFailure", result.Error?.Code);
    }

    [Il2CppDumpIntegrationFact]
    public async Task Update_RealIl2CppDumperDumpProducesRuntimeOpcodeTable()
    {
        var dumpPath = Environment.GetEnvironmentVariable("DLS_IL2CPP_DUMP_PATH")!;
        using var game = new GameInstallFixture();
        await game.CreateAsync("2022.3.62f2 Doomsday_Steam 1.63.0");
        var destination = Path.Combine(
            Path.GetDirectoryName(game.Root)!, "outside", "opcodes.json");
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("0.0.0", new Dictionary<int, string>()));

        var result = await service.UpdateAsync(new OpcodeUpdateRequest(game.Root, dumpPath));

        Assert.Equal(OpcodeUpdateStatus.Updated, result.Status);
        Assert.Equal("1.63.0", result.Client?.Version);
        Assert.Equal(5956, result.Added);
        Assert.Equal(0, result.Removed);
        Assert.Equal(0, result.Renamed);
        Assert.True(File.Exists(destination));

        Assert.True(result.LayoutMessageCount > 1000,
            $"Expected the full Protomsg layout, got {result.LayoutMessageCount} messages.");
        Assert.True(File.Exists(ProtocolLayoutJsonWriter.LayoutPathFor(destination)));

        var loaded = OpcodeTable.Load(destination, new Dictionary<int, string>(), "unknown");
        Assert.True(loaded.LoadedRuntimeData);
        Assert.Equal(5956, loaded.Names.Count);
        Assert.False(loaded.Names.ContainsKey(0));
        Assert.Equal("KMsgServerTransfer", loaded.Names[1001]);
        Assert.Equal(
            "KMsgGs2ClterritoryKingdomGuildOccupationRecordReply",
            loaded.Names[15977]);
    }

    [Fact]
    public async Task SettingsStore_PreservesExistingLogLevel()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(path, """{"log_level":"debug","opcode_dump_path":"legacy"}""");
        var store = new OpcodeUpdateSettingsStore(path);

        var result = store.Save(new OpcodeUpdateSettings("game"));
        using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));

        Assert.True(result.Succeeded);
        Assert.Equal("debug", document.RootElement.GetProperty("log_level").GetString());
        Assert.Equal("game", document.RootElement.GetProperty("opcode_game_path").GetString());
        Assert.False(document.RootElement.TryGetProperty("opcode_dump_path", out _));
    }

    private sealed class GameInstallFixture : IDisposable
    {
        private readonly string _directory;

        public GameInstallFixture()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "DlsGameInstallTests", Guid.NewGuid().ToString("N"));
            Root = Path.Combine(_directory, "Doomsday");
        }

        public string Root { get; }

        public async Task CreateAsync(string globalManagersContent)
        {
            var data = Path.Combine(Root, "Doomsday_Data");
            var metadataDirectory = Path.Combine(data, "il2cpp_data", "Metadata");
            Directory.CreateDirectory(metadataDirectory);
            await File.WriteAllTextAsync(Path.Combine(Root, "GameAssembly.dll"), "fixture");
            await File.WriteAllBytesAsync(
                Path.Combine(metadataDirectory, "global-metadata.dat"),
                Encoding.ASCII.GetBytes("metadata fixture"));
            await File.WriteAllTextAsync(
                Path.Combine(data, "globalgamemanagers"),
                globalManagersContent);
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }

    public sealed class Il2CppDumpIntegrationFactAttribute : FactAttribute
    {
        public Il2CppDumpIntegrationFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DLS_IL2CPP_DUMP_PATH")))
            {
                Skip = "Set DLS_IL2CPP_DUMP_PATH to an Il2CppDumper dump.cs to run this integration test.";
            }
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsOpcodeSettingsTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class FakeDumperRunner(string directoryPath, string dumpCsPath) : IIl2CppDumperRunner
    {
        public bool Cleaned { get; private set; }

        public Task<OperationResult<Il2CppDumpWorkspace>> GenerateDumpAsync(
            GameClientArtifacts client,
            IProgress<OpcodeUpdateProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<Il2CppDumpWorkspace>.Success(
                new Il2CppDumpWorkspace(directoryPath, dumpCsPath)));

        public OperationResult<bool> CleanupDump(Il2CppDumpWorkspace workspace)
        {
            Directory.Delete(workspace.DirectoryPath, recursive: true);
            Cleaned = true;
            return OperationResult<bool>.Success(true);
        }
    }
}
