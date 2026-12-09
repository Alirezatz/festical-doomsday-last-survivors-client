using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

public class SessionStatsTests
{
    private static PlayerBaseInfo Base(ulong might, ulong food, ulong wood) => new()
    {
        PlayerId = 42,
        Name = "Tester",
        Level = 25,
        Might = might,
        Food = food,
        Wood = wood,
        Steel = 700,
        Oil = 90
    };

    private static ResourceGrant Grant(uint subType, ulong value, uint resType = Protocol.BasicResourceType) =>
        new() { ResType = resType, SubType = subType, Value = value };

    [Fact]
    public void BaselineAndPowerChanges_AreTrackedFromFirstNotice()
    {
        var stats = new SessionStats();
        var t0 = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

        stats.NotePlayerBase(Base(1000, 5000, 100), t0);
        stats.NotePlayerBase(Base(1000, 5000, 100), t0.AddMinutes(1));
        stats.NotePlayerBase(Base(1250, 5200, 100), t0.AddMinutes(5));

        var snapshot = stats.Snapshot(t0.AddMinutes(10));
        Assert.True(snapshot.HasBaseline);
        Assert.Equal(t0, snapshot.ConnectedAtUtc);
        Assert.Equal(1000UL, snapshot.BaselineMight);
        Assert.Equal(5000UL, snapshot.BaselineFood);
        Assert.Equal(600, snapshot.DurationSeconds);
        Assert.Equal(2, snapshot.PowerSamples.Count);
        Assert.Equal(250, snapshot.PowerSamples[1].Delta);
        Assert.Equal(1250UL, snapshot.PowerSamples[1].Might);
    }

    [Fact]
    public void GatherMarch_CreditsOnlyBasicResources()
    {
        var stats = new SessionStats();
        var t0 = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);
        stats.NotePlayerBase(Base(1000, 5000, 100), t0);

        stats.NoteGatherMarch(
            [
                Grant(Protocol.FoodSubType, 300),
                Grant(Protocol.WoodSubType, 50),
                Grant(Protocol.FoodSubType, 999, resType: 9)
            ],
            3963000,
            4437000,
            slotIndex: 2,
            t0.AddMinutes(6));
        stats.NoteUpgrade(1001, 11, 12, "Research Lab", t0.AddMinutes(7));
        stats.NoteResearchUpgrade(5001, 0, 1, "Steel Cutting Tech", t0.AddMinutes(8));
        // The tech notice repeats the deal reply: the duplicate note is dropped.
        stats.NoteResearchUpgrade(5001, 0, 1, "Steel Cutting Tech", t0.AddMinutes(9));
        stats.NoteHeroUpgrade(1094, 9, 10, "Sara Vandermeer", t0.AddMinutes(9));

        var snapshot = stats.Snapshot(t0.AddMinutes(10));
        Assert.Equal(1, snapshot.GatherMarches);
        Assert.Equal(300UL, snapshot.GatheredFood);
        Assert.Equal(50UL, snapshot.GatheredWood);
        Assert.Equal(0UL, snapshot.GatheredSteel);
        Assert.Equal(2, snapshot.RecentGathers.Count);
        Assert.Equal(2, snapshot.RecentGathers[0].SlotIndex);
        var upgrade = Assert.Single(snapshot.Upgrades);
        Assert.Equal(1001u, upgrade.BuildingType);
        Assert.Equal(11u, upgrade.FromLevel);
        Assert.Equal(12u, upgrade.Level);
        Assert.Equal("Research Lab", upgrade.BuildingName);
        var research = Assert.Single(snapshot.ResearchUpgrades);
        Assert.Equal(5001u, research.TechId);
        Assert.Equal(0u, research.FromLevel);
        Assert.Equal(1u, research.Level);
        var hero = Assert.Single(snapshot.HeroUpgrades);
        Assert.Equal(1094UL, hero.HeroId);
        Assert.Equal(9u, hero.FromLevel);
        Assert.Equal(10u, hero.Level);
    }

    [Fact]
    public void AllianceFortClaims_TrackExactTotalsAndRecentClaimHistory()
    {
        var stats = new SessionStats();
        var t0 = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

        stats.NoteAllianceFortClaim(
        [
            Grant(Protocol.FoodSubType, 100),
            Grant(Protocol.FoodSubType, 25),
            Grant(Protocol.WoodSubType, 75),
            Grant(Protocol.FoodSubType, 999, resType: 9)
        ], t0);
        stats.NoteAllianceFortClaim([Grant(Protocol.FoodSubType, 50)], t0.AddMinutes(30));

        var snapshot = stats.Snapshot(t0.AddMinutes(31));

        Assert.Equal(2, snapshot.AllianceFortClaimCount);
        Assert.Equal(175UL, Assert.Single(snapshot.AllianceFortTotals,
            reward => reward.ResType == Protocol.BasicResourceType &&
                      reward.SubType == Protocol.FoodSubType).Value);
        Assert.Equal(75UL, Assert.Single(snapshot.AllianceFortTotals,
            reward => reward.ResType == Protocol.BasicResourceType &&
                      reward.SubType == Protocol.WoodSubType).Value);
        Assert.Equal(999UL, Assert.Single(snapshot.AllianceFortTotals,
            reward => reward.ResType == 9 &&
                      reward.SubType == Protocol.FoodSubType).Value);
        Assert.Equal(2, snapshot.RecentAllianceFortClaims.Count);
        Assert.Equal(t0, snapshot.RecentAllianceFortClaims[0].AtUtc);
        Assert.Equal(4, snapshot.RecentAllianceFortClaims[0].Resources.Count);

        stats.Reset();
        snapshot = stats.Snapshot(t0.AddHours(1));
        Assert.Equal(0, snapshot.AllianceFortClaimCount);
        Assert.Empty(snapshot.AllianceFortTotals);
        Assert.Empty(snapshot.RecentAllianceFortClaims);
    }

    [Fact]
    public void AllianceTechnologyDonations_AggregateLatestPassByTechnology()
    {
        var stats = new SessionStats();
        var t0 = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);

        stats.BeginAllianceTechPass();
        stats.NoteAllianceTechDonation(25001, "Sustained Battle", 1, false, 3, t0);
        stats.NoteAllianceTechDonation(25001, "Sustained Battle", 1, false, 2, t0.AddSeconds(5));
        stats.NoteAllianceTechDonation(25001, "Sustained Battle", 2, false, 2, t0.AddSeconds(10));

        var donation = Assert.Single(stats.Snapshot(t0.AddMinutes(1)).AllianceTechDonations);
        Assert.Equal("Sustained Battle", donation.TechName);
        Assert.Equal(7, donation.Count);
        Assert.Equal(2u, donation.Level);
        Assert.Equal(t0, donation.AtUtc);

        stats.BeginAllianceTechPass();
        Assert.Empty(stats.Snapshot(t0.AddMinutes(2)).AllianceTechDonations);
    }

    [Fact]
    public void Reset_ClearsTheWholeSession()
    {
        var stats = new SessionStats();
        var t0 = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc);
        stats.NotePlayerBase(Base(1000, 5000, 100), t0);
        stats.NoteGatherMarch([Grant(Protocol.FoodSubType, 300)], 1, 2, -1, t0);
        stats.BeginAllianceTechPass();
        stats.NoteAllianceTechDonation(25001, "Sustained Battle", 1, false, 1, t0);

        stats.Reset();

        var snapshot = stats.Snapshot(t0.AddMinutes(1));
        Assert.False(snapshot.HasBaseline);
        Assert.Equal(0, snapshot.GatherMarches);
        Assert.Equal(0UL, snapshot.GatheredFood);
        Assert.Empty(snapshot.PowerSamples);
        Assert.Empty(snapshot.RecentGathers);
        Assert.Empty(snapshot.AllianceTechDonations);
    }
}

public class AccountSessionRefineryTests
{
    [Fact]
    public void RefineryBuildingState_DrivesMissingAndUsableFlags()
    {
        var account = new AccountSession("account.json");
        Assert.False(account.RefineryKnown);
        Assert.False(account.RefineryMissing); // unknown is not "missing"
        Assert.False(account.RefineryUsable);

        account.SetRefineryBuilding(true, false);
        Assert.True(account.RefineryKnown);
        Assert.True(account.RefineryMissing);
        Assert.False(account.RefineryUsable);
        Assert.Equal(Localizer.Instance["RefineryNoRefinery"], account.RefineryTip);

        account.SetRefineryBuilding(true, true);
        Assert.False(account.RefineryMissing);
        Assert.True(account.HasRefinery);
        Assert.True(account.RefineryUsable);
        Assert.Equal(Localizer.Instance["RefineryTip"], account.RefineryTip);

        account.ResetRefineryBuilding();
        Assert.False(account.RefineryKnown);
        Assert.False(account.RefineryMissing);
        Assert.False(account.RefineryUsable);
    }

    [Fact]
    public void SpecialVehicles_AreExposedOrderedAndResetWithRoster()
    {
        var account = new AccountSession("account.json");

        account.SetFarmSpecialVehicles([30001u, 30000u, 30000u]);

        Assert.True(account.SpecialVehiclesKnown);
        Assert.Equal([30000u, 30001u], account.FarmSpecialVehicles.Select(vehicle => vehicle.Id).ToArray());
        Assert.True(account.HasFarmRoster);

        account.ResetFarmRoster();

        Assert.False(account.SpecialVehiclesKnown);
        Assert.Empty(account.FarmSpecialVehicles);
    }

    [Fact]
    public void Disconnect_ResetsRefineryBuildingState()
    {
        var account = new AccountSession("account.json") { IsConnected = true };
        account.SetRefineryBuilding(true, true);
        Assert.True(account.RefineryUsable);

        account.IsConnected = false;

        Assert.False(account.RefineryKnown);
        Assert.False(account.RefineryUsable);
    }
}
