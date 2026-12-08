using System.IO;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Tests;

public class SectionBFarmLogicTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NoteServerError_LadderIsPerErrorClassNotPerSlotTotal()
    {
        var ledger = new FarmTargetLedger();

        // One class escalates on its own ladder: 30, 60, 120, 240, capped 300.
        var delays = Enumerable.Range(0, 5)
            .Select(_ => ledger.NoteServerError(0, "error_5005", T0))
            .Select(delay => delay.TotalSeconds)
            .ToArray();
        Assert.Equal([30d, 60d, 120d, 240d, 300d], delays);

        // A different error class starts its own ladder at the bottom
        // (docs/auto-farm-lifecycle.md: "distinct counters per class"),
        // even though the slot total is already five deep.
        var otherClass = ledger.NoteServerError(0, "error_5016", T0);
        Assert.Equal(30d, otherClass.TotalSeconds);
        Assert.Equal(6, ledger.ServerErrorTotal(0));
    }

    [Fact]
    public void ClearTargets_AlsoClearsServerErrorLadders()
    {
        var ledger = new FarmTargetLedger();
        ledger.NoteServerError(2, "error_5005", T0);
        ledger.NoteServerError(2, "error_5005", T0);
        ledger.NoteServerError(2, "error_5005", T0);

        // Reconnect/session reset goes through ClearTargets: a fresh
        // session must not inherit the previous session's backoff.
        ledger.ClearTargets();

        Assert.Equal(0, ledger.ServerErrorTotal(2));
        Assert.Empty(ledger.ServerErrorClasses(2));
        Assert.Equal(30d, ledger.NoteServerError(2, "error_5005", T0).TotalSeconds);
    }

    [Fact]
    public void ClassifyStop_EquidistantStopWithinRadiusOfBothIsAtNodeNotHome()
    {
        // docs: a stop on the node is the arrival even when the node sits
        // right next to the castle, and only a stop *nearer* the castle
        // than to its node is the return home. Equidistant is not nearer.
        var stop = FarmMarchGeometry.ClassifyStop(
            x: 1030, y: 1000,
            hasCastle: true, castleX: 1000, castleY: 1000,
            hasNode: true, nodeX: 1060, nodeY: 1000);

        Assert.Equal(FarmMarchStop.AtNode, stop);
    }

    [Fact]
    public void BuffCatalog_RejectsNullEntriesWithInvalidDataNotNullReference()
    {
        // A short/corrupt on-disk catalog must surface as InvalidDataException,
        // which LoadDefault catches and degrades to Empty. A raw
        // NullReferenceException escapes that catch (and, via GrowUP's
        // EmitGrowUpState, can abort a disconnect mid-teardown).
        Assert.Throws<InvalidDataException>(() => new BuffCatalog(1, [null!], []));
        Assert.Throws<InvalidDataException>(() => new BuffCatalog(1, [], [null!]));
    }

    [Fact]
    public void CityGrowthCatalog_RejectsNullEntriesWithInvalidDataNotNullReference()
    {
        // GrowUP only catches InvalidDataException for a broken city catalog
        // and stops with an actionable message; a NullReferenceException
        // would retry forever in the planning loop instead.
        var noResources = new CityBuildingLevelRule(1, 1, 0, null!, [], 0, "k");
        Assert.Throws<InvalidDataException>(() =>
            new CityGrowthCatalog(1, [noResources], new Dictionary<uint, string>()));

        var noBuildings = new CityBuildingLevelRule(1, 1, 0, [], null!, 0, "k");
        Assert.Throws<InvalidDataException>(() =>
            new CityGrowthCatalog(1, [noBuildings], new Dictionary<uint, string>()));

        Assert.Throws<InvalidDataException>(() =>
            new CityGrowthCatalog(1, [null!], new Dictionary<uint, string>()));

        var nullRequirement = new CityBuildingLevelRule(1, 1, 0, [null!], [], 0, "k");
        Assert.Throws<InvalidDataException>(() =>
            new CityGrowthCatalog(1, [nullRequirement], new Dictionary<uint, string>()));
    }

    [Fact]
    public void TradingPostLevels_AllIsNotTheSharedMutableArray()
    {
        // All hands the static table to every caller; exposing the backing
        // array itself lets any caller rewrite the shared rows for every
        // account (a cast to TradingPostLevel[] must not be possible).
        Assert.Null(TradingPostLevels.All as TradingPostLevel[]);
        Assert.NotNull(TradingPostLevels.Find(25));
    }

    [Fact]
    public void IsVehicleEquipRejection_RequiresBothCodeAndConfiguredVehicle()
    {
        // Pattern precedence (`or` looser than `&&`) used to make error 16605
        // alone count as a vehicle refusal even with no vehicle configured,
        // which misclassified the rejection (flat 2 s retry, vehicle disabled,
        // no node exclusion) instead of the normal error ladder.
        Assert.True(BackendService.IsVehicleEquipRejection(16605, 7));
        Assert.True(BackendService.IsVehicleEquipRejection(16620, 7));
        Assert.False(BackendService.IsVehicleEquipRejection(16605, 0));
        Assert.False(BackendService.IsVehicleEquipRejection(16620, 0));
        Assert.False(BackendService.IsVehicleEquipRejection(5017, 7));
    }
}
