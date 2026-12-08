using System.IO;
using System.Text;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

// Section D repros: writer validation and dump-parser strictness.
// Each fact fails against the pre-fix code.
public class SectionDWriterParserTests
{
    [Fact]
    public async Task LayoutWriter_NullComponents_ReturnsFailureInsteadOfThrowing()
    {
        using var directory = new TemporaryDirectory();
        var writer = new ProtocolLayoutJsonWriter();
        var path = Path.Combine(directory.Path, "protocol-layout.json");

        var nullSnapshot = await writer.WriteAsync(path, "1.0.0", null!);

        var messages = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        messages["MsgX"] = null!;
        var enums = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        enums["Ns.Enum"] = new Dictionary<string, int> { ["Member"] = 1 };
        var nullInner = await writer.WriteAsync(
            path, "1.0.0", new ProtocolLayoutSnapshot(messages, enums));

        var okMessages = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        okMessages["MsgX"] = new Dictionary<string, int> { ["F"] = 1 };
        var nullEnums = await writer.WriteAsync(
            path, "1.0.0", new ProtocolLayoutSnapshot(okMessages, null!));

        Assert.False(nullSnapshot.Succeeded);
        Assert.False(nullInner.Succeeded);
        Assert.False(nullEnums.Succeeded);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task LayoutWriter_EmptyMessages_ReturnsFailureAndWritesNothing()
    {
        using var directory = new TemporaryDirectory();
        var writer = new ProtocolLayoutJsonWriter();
        var path = Path.Combine(directory.Path, "protocol-layout.json");
        var snapshot = new ProtocolLayoutSnapshot(
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, IReadOnlyDictionary<string, int>>());

        var result = await writer.WriteAsync(path, "1.0.0", snapshot);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task LayoutWriter_NonPositiveFieldNumber_ReturnsFailureAndWritesNothing()
    {
        using var directory = new TemporaryDirectory();
        var writer = new ProtocolLayoutJsonWriter();
        var path = Path.Combine(directory.Path, "protocol-layout.json");

        foreach (var number in new[] { 0, -2 })
        {
            var messages = new Dictionary<string, IReadOnlyDictionary<string, int>>();
            messages["MsgX"] = new Dictionary<string, int> { ["F"] = number };
            var snapshot = new ProtocolLayoutSnapshot(
                messages,
                new Dictionary<string, IReadOnlyDictionary<string, int>>());

            var result = await writer.WriteAsync(path, "1.0.0", snapshot);

            Assert.False(result.Succeeded, $"field number {number} must be rejected");
            Assert.False(File.Exists(path));
        }
    }

    [Fact]
    public async Task OpcodeWriter_DuplicateNames_ReturnsFailureAndWritesNothing()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        var table = new Dictionary<int, string> { [1] = "KMsgA", [2] = "KMsgA" };

        var result = await new OpcodeJsonWriter().WriteAsync(path, "1.0.0", table);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidOpcodeData", result.Error?.Code);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task OpcodeWriter_NullTable_ReturnsFailureInsteadOfThrowing()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");

        var result = await new OpcodeJsonWriter().WriteAsync(path, "1.0.0", null!);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void OpcodeTableLoad_DuplicateNames_FallsBackToCompiledDefaults()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "opcodes.json");
        File.WriteAllText(
            path,
            "// client-version: 1.2.0\n" +
            "{\"schemaVersion\":1,\"clientVersion\":\"1.2.0\"," +
            "\"opcodes\":{\"1\":\"KMsgA\",\"2\":\"KMsgA\"}}\n");

        var result = OpcodeTable.Load(
            path,
            new Dictionary<int, string> { [9] = "compiled" },
            "1.0.0");

        Assert.False(result.LoadedRuntimeData);
        Assert.Equal("compiled", result.Names[9]);
    }

    [Fact]
    public async Task LayoutSource_TruncatedEnumAtEof_ReturnsFailure()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        var extra =
            "public enum GuildGiftType\n" +
            "{\n" +
            "\tpublic int value__;\n" +
            "\tpublic const GuildGiftType KGuildGiftTypeNormal = 1;\n";
        await File.WriteAllTextAsync(dumpPath, DumpWithConnectionMessages(extra));

        var result = await new Il2CppDumperLayoutSource().ExtractAsync(dumpPath);

        Assert.False(result.Succeeded);
        Assert.Equal("LayoutExtractionFailure", result.Error?.Code);
    }

    [Fact]
    public async Task LayoutSource_ConflictingDuplicateField_ReturnsFailure()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        var extra =
            "public sealed class MsgExtra\n" +
            "{\n" +
            "\tpublic const int FooFieldNumber = 1;\n" +
            "\tpublic const int FooFieldNumber = 2;\n" +
            "}\n";
        await File.WriteAllTextAsync(dumpPath, DumpWithConnectionMessages(extra));

        var result = await new Il2CppDumperLayoutSource().ExtractAsync(dumpPath);

        Assert.False(result.Succeeded);
        Assert.Equal("LayoutExtractionFailure", result.Error?.Code);
    }

    [Fact]
    public async Task LayoutSource_ConflictingDuplicateEnumMember_ReturnsFailure()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        var extra =
            "public enum GuildGiftType\n" +
            "{\n" +
            "\tpublic int value__;\n" +
            "\tpublic const GuildGiftType KGuildGiftTypeNormal = 1;\n" +
            "\tpublic const GuildGiftType KGuildGiftTypeNormal = 2;\n" +
            "}\n";
        await File.WriteAllTextAsync(dumpPath, DumpWithConnectionMessages(extra));

        var result = await new Il2CppDumperLayoutSource().ExtractAsync(dumpPath);

        Assert.False(result.Succeeded);
        Assert.Equal("LayoutExtractionFailure", result.Error?.Code);
    }

    [Fact]
    public async Task OpcodeSource_NonSentinelZeroOpcode_ReturnsFailure()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(
            dumpPath,
            "// Namespace: Msgtype\n" +
            "public enum MsgType\n" +
            "{\n" +
            "\tpublic int value__;\n" +
            "\tpublic const MsgType KMsgBegin = 0;\n" +
            "\tpublic const MsgType KMsgFoo = 0;\n" +
            "\tpublic const MsgType KMsgBar = 7;\n" +
            "}\n");

        var result = await new Il2CppDumperOpcodeSource().ExtractAsync(dumpPath);

        Assert.False(result.Succeeded);
        Assert.Equal("OpcodeParseFailure", result.Error?.Code);
    }

    private static string DumpWithConnectionMessages(string extraProtomsgContent)
    {
        var text = new StringBuilder();
        text.AppendLine("// Namespace: Protomsg");
        foreach (var message in ProtocolLayoutRegistry.ConnectionMessages)
        {
            text.AppendLine("public sealed class " + message);
            text.AppendLine("{");
            text.AppendLine("\tpublic const int FooFieldNumber = 1;");
            text.AppendLine("}");
        }

        text.Append(extraProtomsgContent);
        return text.ToString();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsSectionDTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
