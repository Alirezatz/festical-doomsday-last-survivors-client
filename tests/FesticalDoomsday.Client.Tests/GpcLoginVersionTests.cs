using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

public class GpcLoginVersionTests
{
    [Fact]
    public void ApiUserAgent_UsesActiveOpcodeGameVersion()
    {
        var activeVersion = OpcodeTable.ActiveClientVersion;
        if (GpcLogin.GameVersion == "unknown")
        {
            Assert.Throws<InvalidOperationException>(() => GpcLogin.BuildApiUserAgent());
            return;
        }

        Assert.Equal(activeVersion, GpcLogin.GameVersion);
        Assert.Contains(
            $"Game/{GpcLogin.DefaultGameId}_{activeVersion}+0",
            GpcLogin.BuildApiUserAgent());
    }

    [Fact]
    public void EntryUserAgent_UsesActiveOpcodeGameVersion()
    {
        var activeVersion = OpcodeTable.ActiveClientVersion;
        if (GpcLogin.GameVersion == "unknown")
        {
            Assert.Throws<InvalidOperationException>(() => GpcLogin.BuildEntryUserAgent());
            return;
        }

        Assert.StartsWith($"{GpcLogin.DefaultGameId}/{activeVersion} ",
            GpcLogin.BuildEntryUserAgent());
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
