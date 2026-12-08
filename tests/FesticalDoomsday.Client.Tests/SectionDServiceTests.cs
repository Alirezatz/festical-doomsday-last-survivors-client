using System.IO;
using System.Text;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

// Section D repros: OpcodesUpdateService cancellation during catalog refresh
// and duplicate-name refusal. Each fact fails against the pre-fix code.
public class SectionDServiceTests
{
    [Fact]
    public async Task Update_CancelDuringCatalogRefresh_ReturnsCancelledInsteadOfThrowing()
    {
        using var directory = new TemporaryDirectory();
        var root = CreateGameInstall(directory.Path, includeCatalogBundle: true);
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, BuildFakeDump());
        var destination = Path.Combine(directory.Path, "runtime", "opcodes.json");
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("unknown", new Dictionary<int, string> { [1] = "compiled" }));

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(value =>
        {
            if (value.Message.StartsWith("Refreshing edge servers", StringComparison.Ordinal))
                cts.Cancel();
        });

        var previousPython = Environment.GetEnvironmentVariable("DLS_PYTHON");
        try
        {
            Environment.SetEnvironmentVariable(
                "DLS_PYTHON",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"));
            var result = await service.UpdateAsync(
                new OpcodeUpdateRequest(root, dumpPath), progress, cts.Token);

            Assert.Equal(OpcodeUpdateStatus.Cancelled, result.Status);
            Assert.True(File.Exists(destination),
                "the opcode table was already written before catalog refresh began");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DLS_PYTHON", previousPython);
        }
    }

    [Fact]
    public async Task Update_DuplicateNamesFromSource_IsRefusedBeforeInstall()
    {
        using var directory = new TemporaryDirectory();
        var root = CreateGameInstall(directory.Path, includeCatalogBundle: false);
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, "placeholder; the fake sources ignore content");
        var destination = Path.Combine(directory.Path, "runtime", "opcodes.json");
        var service = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new DuplicateNameOpcodeSource(),
            new OpcodeJsonWriter(),
            destination,
            () => new OpcodeSnapshot("unknown", new Dictionary<int, string> { [1] = "compiled" }),
            layoutSource: new EmptyLayoutSource());

        var result = await service.UpdateAsync(new OpcodeUpdateRequest(root, dumpPath));

        Assert.Equal(OpcodeUpdateStatus.Failed, result.Status);
        Assert.Equal("ParseFailure", result.Error?.Code);
        Assert.False(File.Exists(destination));
    }

    private static string CreateGameInstall(string parent, bool includeCatalogBundle)
    {
        var root = Path.Combine(parent, "Doomsday");
        var data = Path.Combine(root, "Doomsday_Data");
        var metadata = Path.Combine(data, "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadata);
        File.WriteAllText(Path.Combine(root, "GameAssembly.dll"), "fixture");
        File.WriteAllBytes(
            Path.Combine(metadata, "global-metadata.dat"),
            Encoding.ASCII.GetBytes("metadata fixture"));
        File.WriteAllText(
            Path.Combine(data, "globalgamemanagers"),
            "2022.3.62f2 Doomsday_Steam 1.63.0");
        if (includeCatalogBundle)
            Directory.CreateDirectory(Path.Combine(data, "StreamingAssets", "ab"));
        return root;
    }

    private static string BuildFakeDump()
    {
        var text = new StringBuilder();
        text.AppendLine("// Namespace: Msgtype");
        text.AppendLine("public enum MsgType");
        text.AppendLine("{");
        text.AppendLine("\tpublic int value__;");
        text.AppendLine("\tpublic const MsgType KMsgBegin = 0;");
        foreach (var binding in ProtocolBindings.All)
            text.AppendLine($"\tpublic const MsgType {binding.MsgTypeName} = {binding.CompiledValue};");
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

    private sealed class SyncProgress : IProgress<OpcodeUpdateProgress>
    {
        private readonly Action<OpcodeUpdateProgress> _onReport;

        public SyncProgress(Action<OpcodeUpdateProgress> onReport) => _onReport = onReport;

        public void Report(OpcodeUpdateProgress value) => _onReport(value);
    }

    private sealed class DuplicateNameOpcodeSource : IOpcodeSource
    {
        public Task<OperationResult<IReadOnlyDictionary<int, string>>> ExtractAsync(
            string dumpCsPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<IReadOnlyDictionary<int, string>>.Success(
                new Dictionary<int, string> { [1] = "KMsgDup", [2] = "KMsgDup" }));
    }

    private sealed class EmptyLayoutSource : IProtocolLayoutSource
    {
        public Task<OperationResult<ProtocolLayoutSnapshot>> ExtractAsync(
            string dumpCsPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<ProtocolLayoutSnapshot>.Success(
                new ProtocolLayoutSnapshot(
                    new Dictionary<string, IReadOnlyDictionary<string, int>>(),
                    new Dictionary<string, IReadOnlyDictionary<string, int>>())));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsSectionDServiceTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
