using System.IO;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Tests;

public class BuffCatalogTests
{
    private static BuffCatalog SampleCatalog() => new(1,
    [
        new BuffTypeRule(101, 2, 1, "Building Upgrade Speed"),
        new BuffTypeRule(123, 1, 1, "Free Construction Speedup"),
        new BuffTypeRule(105, 2, 0, "Resource for construction")
    ],
    [
        new BuffRule(110, 101, 50, 1, 1),
        new BuffRule(120, 101, 150, 1, 1),
        new BuffRule(9061, 123, 180, 5, 1),
        new BuffRule(7001, 105, -200, 1, 0)
    ]);

    [Fact]
    public void ConstructionBonus_SumsPercentFlatAndCostEffects()
    {
        var bonus = SampleCatalog().ConstructionBonus([110, 120, 9061, 7001, 424242]);

        Assert.Equal(20.0, bonus.UpgradeSpeedPercent);
        Assert.Equal(180L, bonus.FlatSpeedSeconds);
        Assert.Equal(-20.0, bonus.CostRatePercent);
    }

    [Fact]
    public void EffectiveSeconds_AppliesPercentThenFlatAndClamps()
    {
        var bonus = new ConstructionBuffBonus(5, 180, 0);

        Assert.Equal(81_900UL, BuffCatalog.EffectiveSeconds(86_400, bonus));
        Assert.Equal(1UL, BuffCatalog.EffectiveSeconds(60, new ConstructionBuffBonus(99, 9999, 0)));
        Assert.Equal(600UL, BuffCatalog.EffectiveSeconds(600, ConstructionBuffBonus.None));
    }

    [Fact]
    public void Catalog_RejectsDuplicateBuffIds()
    {
        Assert.Throws<InvalidDataException>(() => new BuffCatalog(1,
            [new BuffTypeRule(101, 2, 1, "Building Upgrade Speed")],
            [
                new BuffRule(110, 101, 50, 1, 1),
                new BuffRule(110, 101, 60, 1, 1)
            ]));
    }

    [Fact]
    public void LoadDefault_ContainsExtractedConstructionTypes()
    {
        var catalog = BuffCatalog.LoadDefault();

        Assert.Equal("Building Upgrade Speed",
            catalog.FindType(BuffCatalog.BuildingUpgradeSpeedType)?.Title);
        Assert.Equal("Free Construction Speedup",
            catalog.FindType(BuffCatalog.FreeConstructionSpeedupType)?.Title);
        Assert.NotNull(catalog.FindBuff(110));
        Assert.Equal(5.0, catalog.ConstructionBonus([110]).UpgradeSpeedPercent);
    }

    [Fact]
    public void Load_ReadsRulesFromJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"buff-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"schemaVersion":1,
                 "types":[{"buffType":101,"numberPercent":2,"isGood":1,"title":"Building Upgrade Speed"}],
                 "buffs":[{"buffId":110,"buffType":101,"value":50,"source":1,"isGood":1}]}
                """);

            var catalog = BuffCatalog.Load(path);

            Assert.Equal("Building Upgrade Speed", catalog.TitleOfBuff(110));
            Assert.Equal(string.Empty, catalog.TitleOfBuff(999999));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
