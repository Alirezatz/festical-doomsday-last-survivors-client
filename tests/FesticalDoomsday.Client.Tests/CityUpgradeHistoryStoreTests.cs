using System.IO;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Tests;

public sealed class CityUpgradeHistoryStoreTests
{
    [Fact]
    public void Record_PersistsEntriesAndFillsInPreviouslyUnknownCost()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "FesticalDoomsday.Client.Tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "history.json");
        var startedAt = DateTime.UtcNow;

        try
        {
            var store = new CityUpgradeHistoryStore(path);
            Assert.True(store.Record(new CityUpgradeHistoryEntry(
                startedAt,
                100,
                1000,
                "Headquarters",
                5,
                6,
                false,
                [])));

            var reloaded = new CityUpgradeHistoryStore(path);
            Assert.True(reloaded.Record(new CityUpgradeHistoryEntry(
                startedAt.AddMinutes(1),
                100,
                1000,
                "Headquarters",
                5,
                6,
                true,
                [new CityUpgradeCost(1, 3, "Food", 1200)])));
            Assert.False(reloaded.Record(new CityUpgradeHistoryEntry(
                startedAt.AddMinutes(2),
                100,
                1000,
                "Headquarters",
                5,
                6,
                true,
                [new CityUpgradeCost(1, 3, "Food", 1200)])));

            var saved = Assert.Single(new CityUpgradeHistoryStore(path).Snapshot());
            Assert.Equal(startedAt, saved.AtUtc);
            Assert.True(saved.CostKnown);
            Assert.Equal(new CityUpgradeCost(1, 3, "Food", 1200), Assert.Single(saved.Resources));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Record_ReplacesCatalogCostWithServerReportedCost()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "FesticalDoomsday.Client.Tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "history.json");
        var startedAt = DateTime.UtcNow;

        try
        {
            var store = new CityUpgradeHistoryStore(path);
            Assert.True(store.Record(new CityUpgradeHistoryEntry(
                startedAt,
                100,
                1000,
                "Headquarters",
                5,
                6,
                true,
                [new CityUpgradeCost(1, 3, "Food", 1200)])));

            Assert.True(store.Record(new CityUpgradeHistoryEntry(
                startedAt.AddMinutes(1),
                100,
                1000,
                "Headquarters",
                5,
                6,
                true,
                [new CityUpgradeCost(1, 3, "Food", 1150)])
            {
                CostSource = "server"
            }));

            Assert.False(store.Record(new CityUpgradeHistoryEntry(
                startedAt.AddMinutes(2),
                100,
                1000,
                "Headquarters",
                5,
                6,
                true,
                [new CityUpgradeCost(1, 3, "Food", 1200)])));

            var saved = Assert.Single(new CityUpgradeHistoryStore(path).Snapshot());
            Assert.Equal("server", saved.CostSource);
            Assert.Equal(1150UL, Assert.Single(saved.Resources).Amount);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
