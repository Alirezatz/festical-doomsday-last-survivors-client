using System;
using System.IO;
using System.Text.Json;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// The C# catalog extractors (AssetsTools.NET ports of the former Python
/// scripts): hash/glob unit checks plus an opt-in integration run over a
/// real game install's StreamingAssets/ab directory (DLS_BUNDLE_DIR).
/// </summary>
public class CatalogExtractionTests
{
    [Theory]
    // Vectors from the original Python igg_hash implementation.
    [InlineData("", 46947589u)]
    [InlineData("a", 428027730u)]
    [InlineData("null", 1104952321u)]
    [InlineData("hero_name1004", 1567357039u)]
    [InlineData("troop_name113", 2532452271u)]
    [InlineData("vehicle_name_30000", 1107464481u)]
    [InlineData("world_resource_food_name", 406255369u)]
    public void IggHash_MatchesPythonVectors(string text, uint expected)
    {
        Assert.Equal(expected, PooledStringTable.IggHash(text));
    }

    [Theory]
    [InlineData("gameconfig_troop_449537024.ab", "gameconfig_troop_[0-9]*.ab", true)]
    [InlineData("gameconfig_troop_display_2649286745.ab", "gameconfig_troop_[0-9]*.ab", false)]
    [InlineData("gameconfig_hero_729189543.ab", "gameconfig_hero_[0-9]*.ab", true)]
    [InlineData("gameconfig_hero_animation_1.ab", "gameconfig_hero_[0-9]*.ab", false)]
    [InlineData("gameconfig_string_en_123.ab", "gameconfig_string_en_*.ab", true)]
    [InlineData("gameconfig_vip_1306986203.ab", "gameconfig_vip_*.ab", true)]
    [InlineData("other.ab", "gameconfig_vip_*.ab", false)]
    public void GlobMatch_HandlesBundlePatterns(string fileName, string pattern, bool expected)
    {
        Assert.Equal(expected, BundleTableReader.GlobMatch(fileName, pattern));
    }

    [BundleDirFact]
    public void Extractors_RunAgainstRealGameBundles()
    {
        var bundleDir = Environment.GetEnvironmentVariable("DLS_BUNDLE_DIR")!;
        var outputDir = Path.Combine(Path.GetTempPath(), "DlsCatalogTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDir);
        try
        {
            string Output(string name) => Path.Combine(outputDir, name);
            JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Output(name)));

            Assert.Contains("Exported", CatalogExtractors.ExtractEdgeServers(bundleDir, Output("edge_servers.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractBuffCatalog(bundleDir, Output("buff_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractItemCatalog(bundleDir, Output("item_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractCityGrowthCatalog(bundleDir, Output("city_growth_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractCityBuildings(bundleDir, Output("city_buildings.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractScienceCatalog(bundleDir, Output("science_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractAllianceTechCatalog(bundleDir, Output("alliance_tech_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractFarmCatalog(bundleDir, Output("farm_catalog.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractTradingPostLevels(bundleDir, Output("trading_post_levels.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractNameBook(bundleDir, Output("name_book.json")));
            Assert.Contains("Exported", CatalogExtractors.ExtractBountyCatalog(bundleDir, Output("bounty_catalog.json")));

            using (var edge = Read("edge_servers.json"))
            {
                Assert.True(edge.RootElement.GetProperty("rows").GetArrayLength() > 0);
                Assert.Equal(64, edge.RootElement.GetProperty("source_sha256").GetString()!.Length);
            }

            using (var buff = Read("buff_catalog.json"))
            {
                var types = buff.RootElement.GetProperty("types");
                Assert.Contains(types.EnumerateArray(),
                    type => type.GetProperty("buffType").GetInt64() == 101
                        && type.GetProperty("title").GetString() == "Building Upgrade Speed");
                Assert.True(buff.RootElement.GetProperty("buffs").GetArrayLength() > 0);
            }

            using (var item = Read("item_catalog.json"))
            {
                Assert.True(item.RootElement.GetArrayLength() > 0);
                // Resource stacks carry amt; hero EXP manuals carry hero_exp.
                Assert.All(item.RootElement.EnumerateArray(),
                    entry => Assert.True(
                        entry.TryGetProperty("amt", out var amount) && amount.GetInt64() > 0 ||
                        entry.TryGetProperty("hero_exp", out var heroExp) && heroExp.GetInt64() > 0));
                Assert.Contains(item.RootElement.EnumerateArray(),
                    entry => entry.GetProperty("id").GetInt64() == 53000 &&
                             entry.GetProperty("hero_exp").GetInt64() == 100);
            }

            using (var buildings = Read("city_buildings.json"))
            {
                var entries = buildings.RootElement.GetProperty("buildings");
                Assert.True(entries.GetArrayLength() > 0);
                Assert.Contains(entries.EnumerateArray(),
                    entry => entry.GetProperty("id").GetInt64() == 1001 &&
                             entry.GetProperty("name").GetString() == "Research Lab");
            }

            using (var science = Read("science_catalog.json"))
            {
                Assert.Equal(1001, science.RootElement.GetProperty("labBuildingId").GetInt64());
                Assert.True(science.RootElement.GetProperty("technologies").GetArrayLength() > 0);
                Assert.True(science.RootElement.GetProperty("levels").GetArrayLength() > 0);
            }

            using (var city = Read("city_growth_catalog.json"))
            {
                Assert.True(city.RootElement.GetProperty("rules").GetArrayLength() > 0);
            }

            using (var alliance = Read("alliance_tech_catalog.json"))
            {
                Assert.True(alliance.RootElement.GetProperty("techs").GetArrayLength() > 0);
                Assert.True(alliance.RootElement.GetProperty("maxChances").GetInt64() > 0);
                Assert.Contains(alliance.RootElement.GetProperty("techs").EnumerateArray(),
                    tech => tech.GetProperty("id").GetInt64() == AllianceTechCatalog.SustainedBattleTechnologyId &&
                            tech.GetProperty("name").GetString() == "Sustained Battle");
            }

            using (var farm = Read("farm_catalog.json"))
            {
                Assert.True(farm.RootElement.GetProperty("troops").GetArrayLength() > 0);
                Assert.True(farm.RootElement.GetProperty("heroes").GetArrayLength() > 0);
                Assert.Equal(9, farm.RootElement.GetProperty("refineryLevelExpCosts").GetArrayLength());
                Assert.Contains(farm.RootElement.GetProperty("specialVehicles").EnumerateArray(),
                    vehicle => vehicle.GetProperty("id").GetInt64() == 30000
                        && vehicle.GetProperty("name").GetString() == "Beetle");
            }

            using (var trading = Read("trading_post_levels.json"))
            {
                var levels = trading.RootElement.GetProperty("levels");
                Assert.True(levels.GetArrayLength() >= 25);
                var last = levels.EnumerateArray().Last();
                Assert.Equal(80, last.GetProperty("tradingTax").GetInt64());
            }

            using (var names = Read("name_book.json"))
            {
                Assert.Equal("Kris",
                    names.RootElement.GetProperty("heroes").GetProperty("1004").GetString());
            }

            using (var bounty = Read("bounty_catalog.json"))
            {
                Assert.Equal(100070, bounty.RootElement.GetProperty("ticketItemId").GetInt64());
                Assert.Equal(100, bounty.RootElement.GetProperty("spinCost").GetInt64());
                Assert.Equal(104053, bounty.RootElement.GetProperty("activityId").GetInt64());
            }
        }
        finally
        {
            try { Directory.Delete(outputDir, recursive: true); }
            catch (IOException) { /* best-effort cleanup */ }
        }
    }

    public sealed class BundleDirFactAttribute : FactAttribute
    {
        public BundleDirFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DLS_BUNDLE_DIR")))
            {
                Skip = "Set DLS_BUNDLE_DIR to the game's StreamingAssets/ab directory to run this integration test.";
            }
        }
    }
}
