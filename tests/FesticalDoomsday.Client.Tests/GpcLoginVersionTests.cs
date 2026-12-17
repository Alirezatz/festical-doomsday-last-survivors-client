using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

public class GpcLoginVersionTests
{
    [Fact]
    public void ApiUserAgent_UsesActiveOpcodeGameVersion()
    {
        var activeVersion = OpcodeTable.ActiveClientVersion;

        Assert.Equal(activeVersion, GpcLogin.GameVersion);
        Assert.NotEqual("unknown", GpcLogin.GameVersion);
        Assert.Contains(
            $"Game/{GpcLogin.DefaultGameId}_{activeVersion}+0",
            GpcLogin.BuildApiUserAgent());
    }

    [Fact]
    public void EntryUserAgent_UsesActiveOpcodeGameVersion()
    {
        var activeVersion = OpcodeTable.ActiveClientVersion;

        Assert.StartsWith($"{GpcLogin.DefaultGameId}/{activeVersion} ",
            GpcLogin.BuildEntryUserAgent());
    }

    [Fact]
    public void CompiledVersion_IsUsedUntilRuntimeVersionIsUpdated()
    {
        Assert.Equal("1.64.0", Opcodes.CompiledClientVersion);
        Assert.Contains(
            $"Game/{GpcLogin.DefaultGameId}_1.64.0+0",
            GpcLogin.BuildApiUserAgent(version: Opcodes.CompiledClientVersion));
        Assert.StartsWith($"{GpcLogin.DefaultGameId}/1.64.0 ",
            GpcLogin.BuildEntryUserAgent(version: Opcodes.CompiledClientVersion));
    }

    [Fact]
    public void EntryUserAgent_UsesAnExplicitGameVersion()
    {
        Assert.StartsWith("11201299071/1.64.0 ",
            GpcLogin.BuildEntryUserAgent("11201299071", "1.64.0"));
    }

    [Fact]
    public void ApiUserAgent_RejectsAnUnknownGameVersion()
    {
        Assert.Throws<InvalidOperationException>(
            () => GpcLogin.BuildApiUserAgent(version: "fingerprint:abc123"));
    }
}
