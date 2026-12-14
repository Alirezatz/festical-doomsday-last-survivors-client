using System.Text.Json.Nodes;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// In-process ports of the former Python/UnityPy catalog extractors
/// (<c>tools/extract_*.py</c>), reading the game's bundles with
/// AssetsTools.NET instead. Each method mirrors its Python original:
/// same bundle patterns, same filtering/validation (failing loudly on
/// shape drift), same JSON schema — so the runtime loaders consume the
/// output unchanged, and no Python is needed at update time.
/// </summary>
public static class CatalogExtractors
{
    private static long Int(IReadOnlyDictionary<string, object?> row, string field) =>
        BundleTableReader.GetInt(row, field);

    private static List<object?> List(IReadOnlyDictionary<string, object?> row, string field) =>
        row.TryGetValue(field, out var value) ? BundleTableReader.AsList(value) : [];

    private static List<long> IntList(IReadOnlyDictionary<string, object?> row, string field) =>
        BundleTableReader.GetIntList(row, field);

    private static string FirstKey(IReadOnlyDictionary<string, object?> row, string field)
    {
        var values = BundleTableReader.GetStringList(row, field);
        return values.Count > 0 ? values[0] ?? string.Empty : string.Empty;
    }

    private static string Write(string outputPath, JsonNode payload, string summary)
    {
        BundleTableReader.WriteJsonAtomic(outputPath, payload);
        return summary;
    }

    // ------------------------------------------------------------------ edge

    private static readonly string[] EdgeColumns =
    [
        "kingdom_id", "internal_host", "edge_host",
        "internal_game_port", "edge_game_port", "internal_chat_port", "edge_chat_port"
    ];

    /// <summary>Port of extract_edge_servers.py: the vn_server_edge routing table.</summary>
    public static string ExtractEdgeServers(string bundleDirectory, string outputPath)
    {
        var bundle = BundleTableReader.OneBundle(bundleDirectory, "gameconfig_vn_server_edge_*.ab");
        var rows = BundleTableReader.TableRows(bundle);
        if (rows.Count == 0)
            throw new InvalidOperationException("The edge table contains no rows.");

        var exportedRows = new List<JsonArray>();
        var seenKingdoms = new HashSet<long>();
        var seenHosts = new HashSet<string>();
        foreach (var row in rows)
        {
            BundleTableReader.RequireFields(row, "edge", "Id", "Domain", "EdgeIP",
                "GameSerPort", "EdgeGameSerPort", "ChatSerPort", "EdgeChatSerPort");
            var kingdomId = Int(row, "Id");
            if (kingdomId <= 0)
                throw new InvalidOperationException($"Edge row has invalid kingdom id {kingdomId}.");
            if (!seenKingdoms.Add(kingdomId))
                throw new InvalidOperationException($"Duplicate edge row for kingdom {kingdomId}.");
            var internalHost = BundleTableReader.GetString(row, "Domain") ?? string.Empty;
            var edgeHost = BundleTableReader.GetString(row, "EdgeIP") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(internalHost) || string.IsNullOrWhiteSpace(edgeHost))
                throw new InvalidOperationException($"Edge row {kingdomId} has an empty internal or edge host.");
            if (!seenHosts.Add(internalHost))
                throw new InvalidOperationException($"Duplicate edge internal host '{internalHost}'.");

            long Port(string field)
            {
                var port = Int(row, field);
                if (port < 1 || port > 65535)
                    throw new InvalidOperationException($"Edge row {kingdomId} has invalid port {field}={port}.");
                return port;
            }

            exportedRows.Add(new JsonArray(
                kingdomId, internalHost, edgeHost,
                Port("GameSerPort"), Port("EdgeGameSerPort"), Port("ChatSerPort"), Port("EdgeChatSerPort")));
        }

        var exported = new JsonArray(exportedRows
            .OrderBy(values => values[0]!.GetValue<long>())
            .Select(values => (JsonNode)values)
            .ToArray());

        var payload = new JsonObject
        {
            ["source"] = Path.GetFileName(bundle),
            ["source_sha256"] = BundleTableReader.Sha256Hex(bundle),
            ["columns"] = new JsonArray(EdgeColumns.Select(column => (JsonNode)JsonValue.Create(column)).ToArray()),
            ["rows"] = exported
        };
        return Write(outputPath, payload,
            $"Exported {exported.Count} edge rows from {Path.GetFileName(bundle)} to {outputPath}");
    }

    // ------------------------------------------------------------------ buff

    /// <summary>Port of extract_buff_catalog.py: buff definitions + type titles.</summary>
    public static string ExtractBuffCatalog(string bundleDirectory, string outputPath)
    {
        var buffRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_buff_[0-9]*.ab"));
        var typeRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_buff_type_*.ab"));
        foreach (var row in buffRows)
            BundleTableReader.RequireFields(row, "buff", "BuffId", "BuffType", "Value", "Source", "IsGood");
        foreach (var row in typeRows)
            BundleTableReader.RequireFields(row, "buff type", "BuffType", "NumberPercent", "IsGood", "TitleKey");
        if (buffRows.Count == 0)
            throw new InvalidOperationException("The buff table is empty.");
        if (typeRows.Count == 0)
            throw new InvalidOperationException("The buff-type table is empty.");

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));

        string Resolve(string key) => PooledStringTable.Resolve(strings, key);

        var types = new JsonArray();
        var titles = new Dictionary<long, string>();
        foreach (var row in typeRows)
        {
            var buffType = Int(row, "BuffType");
            if (titles.ContainsKey(buffType))
                throw new InvalidOperationException($"Duplicate buff type {buffType} in the buff-type table.");
            var title = Resolve(FirstKey(row, "TitleKey"));
            titles[buffType] = title;
            types.Add(new JsonObject
            {
                ["buffType"] = buffType,
                ["numberPercent"] = Int(row, "NumberPercent"),
                ["isGood"] = Int(row, "IsGood"),
                ["title"] = title
            });
        }

        // Fail loudly if the construction-relevant types were renumbered.
        foreach (var (buffType, expected) in new Dictionary<long, string>
                 {
                     [101] = "Building Upgrade Speed",
                     [123] = "Free Construction Speedup"
                 })
        {
            if (!titles.TryGetValue(buffType, out var actual) || actual != expected)
            {
                throw new InvalidOperationException(
                    $"BuffType {buffType} title is '{actual}', expected '{expected}'; " +
                    "the game renumbered its buff types and this catalog would be wrong.");
            }
        }

        var buffs = new JsonArray();
        var seenBuffIds = new HashSet<long>();
        foreach (var row in buffRows)
        {
            var buffId = Int(row, "BuffId");
            if (!seenBuffIds.Add(buffId))
                throw new InvalidOperationException($"Duplicate buff id {buffId} in the buff table.");
            buffs.Add(new JsonObject
            {
                ["buffId"] = buffId,
                ["buffType"] = Int(row, "BuffType"),
                ["value"] = Int(row, "Value"),
                ["source"] = Int(row, "Source"),
                ["isGood"] = Int(row, "IsGood")
            });
        }

        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["types"] = types,
            ["buffs"] = buffs
        };
        return Write(outputPath, payload,
            $"Exported {buffs.Count} buffs and {types.Count} buff types to {outputPath}");
    }

    // ------------------------------------------------------------------ item

    /// <summary>Port of extract_item_catalog.py: usable bag resource items.</summary>
    public static string ExtractItemCatalog(string bundleDirectory, string outputPath)
    {
        var resourceNames = new Dictionary<long, string>();
        foreach (var row in BundleTableReader.TableRows(
                     BundleTableReader.OneBundle(bundleDirectory, "gameconfig_basic_resource_*.ab")))
        {
            var tab = Int(row, "Tab");
            if (tab is not (2 or 3 or 4 or 5))
                continue;
            if (resourceNames.ContainsKey(tab))
                throw new InvalidOperationException($"Duplicate basic-resource tab {tab}.");
            resourceNames[tab] = (BundleTableReader.GetString(row, "Icon") ?? string.Empty).ToLowerInvariant();
        }

        if (resourceNames.Count != 4 || !resourceNames.ContainsKey(2) || !resourceNames.ContainsKey(3)
            || !resourceNames.ContainsKey(4) || !resourceNames.ContainsKey(5))
        {
            throw new InvalidOperationException(
                $"Unexpected basic-resource tabs: [{string.Join(", ", resourceNames.Keys.OrderBy(tab => tab))}].");
        }

        var allItemRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_item_[0-9]*.ab"));
        var itemRows = new List<JsonObject>();
        var seenItemIds = new HashSet<long>();
        foreach (var row in allItemRows)
        {
            var basicResource = Int(row, "BasicResource");
            if (!resourceNames.TryGetValue(basicResource, out var resource))
                continue;
            var itemId = Int(row, "ItemId");
            if (!seenItemIds.Add(itemId))
                throw new InvalidOperationException($"Duplicate resource item id {itemId}.");
            var nameKey = BundleTableReader.GetStringList(row, "NameKey");
            if (nameKey.Count < 2 || nameKey[1] is null || !IsNumericAmount(nameKey[1]!))
            {
                throw new InvalidOperationException(
                    $"Resource item {itemId} has no numeric amount in its NameKey: [{string.Join(", ", nameKey)}].");
            }

            var amountText = nameKey[1]!;
            if (!long.TryParse(amountText.Replace(",", string.Empty),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var amount))
            {
                throw new InvalidOperationException(
                    $"Resource item {itemId} has an unparsable amount in its NameKey: {amountText}.");
            }
            if (amount <= 0)
                throw new InvalidOperationException($"Resource item {itemId} has a non-positive amount in its NameKey: {amountText}.");
            itemRows.Add(new JsonObject
            {
                ["id"] = itemId,
                ["name"] = $"{amountText} {Capitalize(resource)}",
                ["type"] = Int(row, "Type"),
                ["res"] = resource,
                ["amt"] = amount
            });
        }

        if (itemRows.Count == 0)
            throw new InvalidOperationException("No usable resource items were found in the item table.");

        // Hero EXP manuals (Battle Manual items): ItemType 21
        // (Protomsg.ItemType.KItemTypeHeroLevelExp, a FollowedEnum whose
        // compiled default this extractor starts from). Each exp item is
        // cross-checked against the reward table: its RewardId must pay
        // exactly the HeroExp player attribute (ResType 4 / SubType 1), and
        // that amount is what one copy grants a hero. A renumbered item type
        // or reward shape therefore fails the update loudly instead of
        // silently feeding the wrong items to heroes.
        const long heroExpItemType = 21;
        const long heroExpRewardType = 4;
        const long heroExpRewardSubType = 1;
        var rewardById = new Dictionary<long, IReadOnlyDictionary<string, object?>>();
        foreach (var row in BundleTableReader.TableRows(
                     BundleTableReader.OneBundle(bundleDirectory, "gameconfig_reward_[0-9]*.ab")))
        {
            var rewardId = Int(row, "Id");
            if (!rewardById.TryAdd(rewardId, row))
                throw new InvalidOperationException($"Duplicate reward id {rewardId} in the reward table.");
        }

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));
        var heroExpItems = 0;
        foreach (var row in allItemRows)
        {
            if (Int(row, "Type") != heroExpItemType)
                continue;
            var itemId = Int(row, "ItemId");
            if (!seenItemIds.Add(itemId))
                throw new InvalidOperationException($"Duplicate item id {itemId} in the item table.");
            var rewardIds = IntList(row, "RewardId");
            if (rewardIds.Count != 1 || !rewardById.TryGetValue(rewardIds[0], out var reward))
                throw new InvalidOperationException($"Hero EXP item {itemId} does not reference exactly one known reward.");
            ulong? exp = null;
            foreach (var grantValue in BundleTableReader.AsList(reward.GetValueOrDefault("ArrTreasuredVos")))
            {
                if (grantValue is not IReadOnlyDictionary<string, object?> grant)
                    continue;
                if (BundleTableReader.GetInt(grant, "ResType") == heroExpRewardType &&
                    BundleTableReader.GetInt(grant, "SubType") == heroExpRewardSubType)
                {
                    exp = (ulong)BundleTableReader.GetInt(grant, "Num");
                }
            }

            if (exp is null or 0)
                throw new InvalidOperationException($"Hero EXP item {itemId} reward {rewardIds[0]} pays no hero experience.");

            var nameKeys = BundleTableReader.GetStringList(row, "NameKey");
            var name = PooledStringTable.Resolve(strings, nameKeys.Count > 0 ? nameKeys[0] ?? string.Empty : string.Empty);
            if (nameKeys.Count > 1 && nameKeys[1] is { } amountText)
                name = name.Replace("{0}", amountText);
            // The pooled text drops the amount parameter, leaving "( EXP)":
            // put the granted amount back inside the parentheses.
            // Invariant formatting: the generated catalog must not depend on
            // the locale of the machine that happened to run Update Client.
            var expText = exp.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
            if (name.Contains("( EXP)"))
                name = name.Replace("( EXP)", $"({expText} EXP)");
            else if (!name.Any(char.IsAsciiDigit))
                name = $"{name} (+{expText} EXP)";

            var entry = new JsonObject
            {
                ["id"] = itemId,
                ["name"] = name,
                ["type"] = heroExpItemType,
                ["hero_exp"] = exp.Value
            };
            // Hero-specific manuals carry a non-empty TypeValue and name their
            // hero in the RoleHead icon (icon_hero1036, icon_hero1065_1);
            // generic manuals (53000-53007) have an empty TypeValue.
            if (IntList(row, "TypeValue").Count > 0)
            {
                var roleHead = BundleTableReader.GetString(row, "RoleHead") ?? string.Empty;
                var match = System.Text.RegularExpressions.Regex.Match(roleHead, @"^icon_hero(\d+)");
                if (!match.Success)
                    throw new InvalidOperationException($"Hero-specific EXP item {itemId} has an unparsable RoleHead '{roleHead}'.");
                entry["target_hero"] = long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }

            itemRows.Add(entry);
            heroExpItems++;
        }

        if (heroExpItems == 0)
            throw new InvalidOperationException("No hero EXP items were found in the item table.");

        var sorted = new JsonArray(itemRows
            .OrderBy(item => item["id"]!.GetValue<long>())
            .Select(item => (JsonNode)item)
            .ToArray());
        return Write(outputPath, sorted,
            $"Exported {sorted.Count} usable resource items to {outputPath}");
    }

    // ASCII digits only: char.IsDigit also accepts e.g. Persian/Arabic-Indic
    // digits, which the invariant parser below then rejects with a bare
    // FormatException that aborts the whole catalog refresh.
    private static bool IsNumericAmount(string text) =>
        text.Length > 0 && char.IsAsciiDigit(text[0]) && char.IsAsciiDigit(text[^1])
        && text.All(c => char.IsAsciiDigit(c) || c == ',');

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // ------------------------------------------------------------ city growth

    /// <summary>Port of extract_city_growth_catalog.py: building-level requirements.</summary>
    public static string ExtractCityGrowthCatalog(string bundleDirectory, string outputPath)
    {
        var levelRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_city_building_level_*.ab"));
        var buildingRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_city_building_[0-9]*.ab"));
        var resourceRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_basic_resource_*.ab"));
        foreach (var row in levelRows)
        {
            BundleTableReader.RequireFields(row, "building level",
                "Id", "Level", "AbNumber", "Time", "RequestResource", "RequestBuilding");
        }

        foreach (var row in buildingRows)
            BundleTableReader.RequireFields(row, "building", "Id", "NameKey");
        foreach (var row in resourceRows)
            BundleTableReader.RequireFields(row, "basic resource", "Tab", "Icon");

        var names = new Dictionary<long, string>();
        foreach (var row in buildingRows)
        {
            var buildingId = Int(row, "Id");
            if (names.ContainsKey(buildingId))
                throw new InvalidOperationException($"Duplicate building id {buildingId} in the building table.");
            names[buildingId] = FirstKey(row, "NameKey");
        }

        var resourceNames = new Dictionary<long, string>();
        foreach (var row in resourceRows)
        {
            var tab = Int(row, "Tab");
            if (tab is not (2 or 3 or 4 or 5))
                continue;
            if (resourceNames.ContainsKey(tab))
                throw new InvalidOperationException($"Duplicate basic-resource tab {tab} in the resource table.");
            resourceNames[tab] = BundleTableReader.GetString(row, "Icon") ?? string.Empty;
        }

        if (resourceNames.Count != 4)
        {
            throw new InvalidOperationException(
                $"Unexpected basic-resource tabs: [{string.Join(", ", resourceNames.Keys.OrderBy(tab => tab))}].");
        }

        if (levelRows.Count == 0)
            throw new InvalidOperationException("The building-level table is empty.");

        List<List<long>> NestedRows(IReadOnlyDictionary<string, object?> row, string field, int expectedLength, string label)
        {
            if (!row.TryGetValue(field, out var value) || value is null)
                return [];

            var result = new List<List<long>>();
            foreach (var entry in BundleTableReader.AsList(value))
            {
                var ints = BundleTableReader.AsList(entry).Select(BundleTableReader.ToInt64).ToList();
                if (ints.Count != expectedLength)
                    throw new InvalidOperationException($"Unexpected {label} entry shape in the local game table.");
                result.Add(ints);
            }

            return result;
        }

        var rules = new JsonArray();
        var seenVariants = new HashSet<(long, long, long)>();
        foreach (var row in levelRows)
        {
            var buildingId = Int(row, "Id");
            var level = Int(row, "Level");
            var abNumber = Int(row, "AbNumber");
            if (buildingId <= 0 || level <= 0 || abNumber < 0)
            {
                throw new InvalidOperationException(
                    $"Building-level row has an invalid id/level/AB number: id={buildingId}, level={level}, abNumber={abNumber}.");
            }

            if (!names.ContainsKey(buildingId))
            {
                throw new InvalidOperationException(
                    $"Building-level row references building {buildingId}, which has no building row.");
            }

            if (!seenVariants.Add((buildingId, level, abNumber)))
                throw new InvalidOperationException($"Duplicate building-level variant: building {buildingId} level {level} AB {abNumber}.");

            var resources = new JsonArray();
            foreach (var (kind, resourceId, amount) in
                     NestedRows(row, "RequestResource", 3, "resource requirement").Select(v => (v[0], v[1], v[2])))
            {
                if (kind < 0 || resourceId <= 0 || amount <= 0)
                {
                    throw new InvalidOperationException(
                        $"Building {buildingId} level {level} has an invalid resource requirement: type={kind}, id={resourceId}, amount={amount}.");
                }

                resources.Add(new JsonObject
                {
                    ["type"] = kind,
                    ["id"] = resourceId,
                    ["amount"] = amount
                });
            }

            var buildings = new JsonArray();
            foreach (var (requiredId, requiredLevel) in
                     NestedRows(row, "RequestBuilding", 2, "building prerequisite").Select(v => (v[0], v[1])))
            {
                if (requiredId <= 0 || requiredLevel <= 0)
                {
                    throw new InvalidOperationException(
                        $"Building {buildingId} level {level} has an invalid building prerequisite: building={requiredId}, level={requiredLevel}.");
                }

                buildings.Add(new JsonObject
                {
                    ["buildingId"] = requiredId,
                    ["level"] = requiredLevel
                });
            }

            var timeSeconds = Int(row, "Time");
            if (timeSeconds < 0)
                throw new InvalidOperationException($"Building {buildingId} level {level} has a negative build time: {timeSeconds}.");

            rules.Add(new JsonObject
            {
                ["buildingId"] = buildingId,
                ["level"] = level,
                ["abNumber"] = abNumber,
                ["resources"] = resources,
                ["buildings"] = buildings,
                ["timeSeconds"] = timeSeconds,
                ["nameKey"] = names[buildingId]
            });
        }

        var resourceNamesJson = new JsonObject();
        foreach (var (tab, icon) in resourceNames)
            resourceNamesJson[tab.ToString(System.Globalization.CultureInfo.InvariantCulture)] = icon;

        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["rules"] = rules,
            ["resourceNames"] = resourceNamesJson
        };
        return Write(outputPath, payload,
            $"Exported {rules.Count} building-level rules to {outputPath}");
    }

    // ------------------------------------------------------------ city buildings

    /// <summary>
    /// Building display names and footprint sizes from
    /// <c>gameconfig_city_building</c>: the resolved English name of each
    /// building type plus its Size (the tile footprint side the city grid
    /// uses when placing a new building). Names come from the pooled English
    /// string table, so an unknown key keeps an empty name instead of failing.
    /// </summary>
    public static string ExtractCityBuildings(string bundleDirectory, string outputPath)
    {
        var buildingRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_city_building_[0-9]*.ab"));
        foreach (var row in buildingRows)
            BundleTableReader.RequireFields(row, "building", "Id", "NameKey", "Size");

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));

        var buildings = new List<JsonObject>();
        var seen = new HashSet<long>();
        foreach (var row in buildingRows)
        {
            var buildingId = Int(row, "Id");
            if (buildingId <= 0 || !seen.Add(buildingId))
                throw new InvalidOperationException($"Invalid or duplicate building id {buildingId} in the building table.");
            var size = Int(row, "Size");
            if (size < 0)
                throw new InvalidOperationException($"Building {buildingId} has a negative footprint size {size}.");
            buildings.Add(new JsonObject
            {
                ["id"] = buildingId,
                ["name"] = PooledStringTable.Resolve(strings, FirstKey(row, "NameKey")),
                ["size"] = size
            });
        }

        if (buildings.Count == 0)
            throw new InvalidOperationException("The building table is empty.");

        var sorted = new JsonArray(buildings
            .OrderBy(building => building["id"]!.GetValue<long>())
            .Select(building => (JsonNode)building)
            .ToArray());
        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["buildings"] = sorted
        };
        return Write(outputPath, payload,
            $"Exported {sorted.Count} city buildings to {outputPath}");
    }

    // ------------------------------------------------------------- personal science

    /// <summary>
    /// Personal Research Lab technologies from <c>gameconfig_science</c> (per
    /// level: prerequisites, lab level, resources, time) and
    /// <c>gameconfig_science_node</c> (tree index, max level, switch cooldown,
    /// display name). The lab building id is read from the rows themselves
    /// (RequestCollegeLv) and must be uniform, so a renumbered lab type in the
    /// game tables is followed instead of breaking.
    /// </summary>
    public static string ExtractScienceCatalog(string bundleDirectory, string outputPath)
    {
        var nodeRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_science_node_[0-9]*.ab"));
        var levelRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_science_[0-9]*.ab"));
        foreach (var row in nodeRows)
            BundleTableReader.RequireFields(row, "science node", "Id", "MaxLv", "Index", "SwitchCd", "NameKey");
        foreach (var row in levelRows)
            BundleTableReader.RequireFields(row, "science level", "Id", "Lv", "RequestScience", "RequestCollegeLv", "ResourceCost", "Time");
        if (nodeRows.Count == 0 || levelRows.Count == 0)
            throw new InvalidOperationException("The personal science tables are empty.");

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));

        List<List<long>> NestedRows(IReadOnlyDictionary<string, object?> row, string field, int expectedLength, string label)
        {
            var result = new List<List<long>>();
            foreach (var entry in BundleTableReader.AsList(row.GetValueOrDefault(field)))
            {
                var ints = BundleTableReader.AsList(entry).Select(BundleTableReader.ToInt64).ToList();
                if (ints.Count != expectedLength)
                    throw new InvalidOperationException($"Unexpected {label} entry shape in the local game table.");
                result.Add(ints);
            }

            return result;
        }

        var technologies = new JsonArray();
        var maxLevels = new Dictionary<long, long>();
        foreach (var row in nodeRows)
        {
            var techId = Int(row, "Id");
            var maxLevel = Int(row, "MaxLv");
            if (techId <= 0 || maxLevel <= 0 || !maxLevels.TryAdd(techId, maxLevel))
                throw new InvalidOperationException($"Invalid or duplicate science node id {techId}.");
            technologies.Add(new JsonObject
            {
                ["id"] = techId,
                ["index"] = Int(row, "Index"),
                ["maxLevel"] = maxLevel,
                ["switchCd"] = Int(row, "SwitchCd"),
                ["name"] = PooledStringTable.Resolve(strings, FirstKey(row, "NameKey"))
            });
        }

        var levels = new JsonArray();
        var seenLevels = new HashSet<(long, long)>();
        var labBuildingVotes = new Dictionary<long, int>();
        foreach (var row in levelRows)
        {
            var techId = Int(row, "Id");
            var level = Int(row, "Lv");
            if (!maxLevels.TryGetValue(techId, out var maxLevel))
                throw new InvalidOperationException($"Science level row references unknown technology {techId}.");
            if (level <= 0 || level > maxLevel || !seenLevels.Add((techId, level)))
                throw new InvalidOperationException($"Invalid or duplicate science level: technology {techId} level {level}.");

            // RequestCollegeLv is a generic [buildingId, level] requirement
            // (the Research Lab for most rows, the Castle HQ for a few), so
            // each level row keeps its own pair and the planner checks the
            // city's actual building levels.
            var labRequirement = IntList(row, "RequestCollegeLv");
            if (labRequirement.Count != 2 || labRequirement[0] <= 0 || labRequirement[1] <= 0)
                throw new InvalidOperationException($"Technology {techId} level {level} has an invalid lab requirement: [{string.Join(", ", labRequirement)}].");
            labBuildingVotes.TryGetValue(labRequirement[0], out var votes);
            labBuildingVotes[labRequirement[0]] = votes + 1;

            var requires = new JsonArray();
            foreach (var (requiredId, requiredLevel) in
                     NestedRows(row, "RequestScience", 2, "science prerequisite").Select(v => (v[0], v[1])))
            {
                if (requiredId <= 0 || requiredLevel <= 0)
                    throw new InvalidOperationException($"Technology {techId} level {level} has an invalid science prerequisite.");
                requires.Add(new JsonArray(requiredId, requiredLevel));
            }

            var resources = new JsonArray();
            foreach (var (kind, resourceId, amount) in
                     NestedRows(row, "ResourceCost", 3, "science resource cost").Select(v => (v[0], v[1], v[2])))
            {
                if (kind < 0 || resourceId <= 0 || amount <= 0)
                    throw new InvalidOperationException($"Technology {techId} level {level} has an invalid resource cost.");
                resources.Add(new JsonObject
                {
                    ["type"] = kind,
                    ["id"] = resourceId,
                    ["amount"] = amount
                });
            }

            var timeSeconds = Int(row, "Time");
            if (timeSeconds < 0)
                throw new InvalidOperationException($"Technology {techId} level {level} has a negative research time.");

            levels.Add(new JsonObject
            {
                ["id"] = techId,
                ["level"] = level,
                ["requires"] = requires,
                ["reqBuildingId"] = labRequirement[0],
                ["reqBuildingLevel"] = labRequirement[1],
                ["resources"] = resources,
                ["timeSeconds"] = timeSeconds
            });
        }

        if (labBuildingVotes.Count == 0)
            throw new InvalidOperationException("No science level row names a lab building.");
        // The lab building is the requirement building most rows name (the
        // Research Lab); it only feeds messages, the planner uses per-level pairs.
        var labBuildingId = labBuildingVotes.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;

        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["labBuildingId"] = labBuildingId,
            ["technologies"] = technologies,
            ["levels"] = levels
        };
        return Write(outputPath, payload,
            $"Exported {technologies.Count} technologies ({levels.Count} levels) to {outputPath}");
    }

    // --------------------------------------------------------- alliance tech

    /// <summary>Port of extract_alliance_tech_catalog.py: GuildTech science tables.</summary>
    public static string ExtractAllianceTechCatalog(string bundleDirectory, string outputPath)
    {
        const long guildTechParamType = 39;

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));
        var nodes = new Dictionary<long, (long MaxLv, long Index, string Name)>();
        foreach (var row in BundleTableReader.TableRows(
                     BundleTableReader.OneBundle(bundleDirectory, "gameconfig_union_science_node_*.ab")))
        {
            var techId = Int(row, "Id");
            if (nodes.ContainsKey(techId))
                throw new InvalidOperationException($"Duplicate union science node id {techId}.");
            nodes[techId] = (
                Int(row, "MaxLv"),
                Int(row, "Index"),
                PooledStringTable.Resolve(strings, FirstKey(row, "NameKey")));
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException("The union science node table is empty.");

        var levelsByTech = new Dictionary<long, List<JsonObject>>();
        var scienceTypeByTech = new Dictionary<long, long>();
        var seenLevels = new HashSet<(long, long)>();
        foreach (var row in BundleTableReader.TableRows(
                     BundleTableReader.OneBundle(bundleDirectory, "gameconfig_union_science_[0-9]*.ab")))
        {
            var techId = Int(row, "Id");
            if (!nodes.ContainsKey(techId))
                throw new InvalidOperationException($"Technology {techId} has levels but no node row.");
            var level = Int(row, "Lv");
            if (!seenLevels.Add((techId, level)))
                throw new InvalidOperationException(
                    $"Technology {techId} has duplicate level rows for level {level}.");

            var kind = row.TryGetValue("Type", out var typeValue)
                ? BundleTableReader.AsList(typeValue).Select(BundleTableReader.ToInt64).ToList()
                : [];
            if (kind.Count != 2)
            {
                throw new InvalidOperationException(
                    $"Technology {techId} level {level} has a malformed Type (expected 2 values, got {kind.Count}).");
            }

            var requires = new JsonArray();
            foreach (var pairValue in List(row, "RequestScience"))
            {
                var pair = BundleTableReader.AsList(pairValue).Select(BundleTableReader.ToInt64).ToList();
                if (pair.Count != 2)
                    throw new InvalidOperationException(
                        $"Technology {techId} level {level} has a malformed prerequisite (expected 2 values, got {pair.Count}).");
                requires.Add(new JsonArray(pair[0], pair[1]));
            }

            if (!levelsByTech.TryGetValue(techId, out var levels))
                levelsByTech[techId] = levels = [];
            levels.Add(new JsonObject
            {
                ["lv"] = level,
                ["progress"] = Int(row, "DonationProgress"),
                ["res"] = kind[0],
                ["amount"] = kind[1],
                ["requires"] = requires
            });
            var scienceType = Int(row, "ScienceType");
            if (scienceTypeByTech.TryGetValue(techId, out var existing)
                && existing != scienceType)
            {
                throw new InvalidOperationException(
                    $"Technology {techId} mixes science types across its levels.");
            }

            scienceTypeByTech[techId] = scienceType;
        }

        var techs = new JsonArray();
        foreach (var techId in nodes.Keys.OrderBy(id => id))
        {
            var levels = levelsByTech.TryGetValue(techId, out var found)
                ? found.OrderBy(level => level["lv"]!.GetValue<long>()).ToList()
                : [];
            if (levels.Count == 0)
                throw new InvalidOperationException($"Technology {techId} has a node row but no level rows.");
            var (maxLv, index, name) = nodes[techId];
            var levelNumbers = levels.Select(level => level["lv"]!.GetValue<long>()).ToList();
            if (!levelNumbers.SequenceEqual(Enumerable.Range(1, checked((int)maxLv)).Select(i => (long)i)))
            {
                throw new InvalidOperationException(
                    $"Technology {techId} has maxLv {maxLv} but level rows [{string.Join(", ", levelNumbers)}].");
            }

            techs.Add(new JsonObject
            {
                ["id"] = techId,
                ["name"] = name,
                ["maxLv"] = maxLv,
                ["index"] = index,
                ["scienceType"] = scienceTypeByTech[techId],
                ["levels"] = new JsonArray(levels.Select(level => (JsonNode)level).ToArray())
            });
        }

        var parms = new Dictionary<long, long>();
        foreach (var row in BundleTableReader.TableRows(
                     BundleTableReader.OneBundle(bundleDirectory, "gameconfig_game_param_*.ab")))
        {
            if (Int(row, "Type") != guildTechParamType)
                continue;
            var values = IntList(row, "Value");
            if (values.Count == 0)
                continue;
            var paramIndex = Int(row, "Index");
            if (parms.ContainsKey(paramIndex))
                throw new InvalidOperationException($"Duplicate GuildTech game parameter index {paramIndex}.");
            parms[paramIndex] = values[0];
        }

        if (!parms.ContainsKey(4) || !parms.ContainsKey(5))
        {
            throw new InvalidOperationException(
                $"GuildTech game parameters (type {guildTechParamType}) are incomplete: [{string.Join(", ", parms.Keys.OrderBy(i => i))}].");
        }

        var payload = new JsonObject
        {
            ["maxChances"] = parms[4],
            ["refillSeconds"] = parms[5],
            ["techs"] = techs
        };
        return Write(outputPath, payload,
            $"Exported {techs.Count} alliance technologies ({parms[4]} max chances, one per {parms[5]}s) to {outputPath}");
    }

    // ------------------------------------------------------------------ farm

    /// <summary>Port of extract_farm_catalog.py: farm tables + Refinery costs/seeds + special vehicles.</summary>
    public static string ExtractFarmCatalog(string bundleDirectory, string outputPath)
    {
        var troopRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_troop_[0-9]*.ab"));
        var heroRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_hero_[0-9]*.ab"));
        var nodeRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_world_resource_*.ab"));
        var castleRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_city_castle_lv_*.ab"));
        var vipRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_vip_*.ab"));
        var refineryLvRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_troopequip_farm_lv_*.ab"));
        var refinerySeedRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_troopequip_farm_seed_*.ab"));
        var vehicleRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_workshop_vehicle_[0-9]*.ab"));

        foreach (var row in troopRows)
            BundleTableReader.RequireFields(row, "troop", "Id", "Type", "Rank", "Series", "Capacity", "TimeCost", "Power", "Speed");
        foreach (var row in heroRows)
            BundleTableReader.RequireFields(row, "hero", "HeroId", "HeroType", "HeroQuality");
        foreach (var row in nodeRows)
            BundleTableReader.RequireFields(row, "world resource", "Id", "Type", "Level", "ResourceCount", "HourGet", "RequestScience");
        foreach (var row in castleRows)
            BundleTableReader.RequireFields(row, "city castle level", "CastleLv", "QueueNum", "TroopCapacity");
        foreach (var row in vipRows)
            BundleTableReader.RequireFields(row, "vip", "Level", "Queue");
        foreach (var row in refineryLvRows)
            BundleTableReader.RequireFields(row, "troopequip farm level", "Lv", "Castexp");
        foreach (var row in refinerySeedRows)
            BundleTableReader.RequireFields(row, "troopequip farm seed", "Id", "Itemid");
        foreach (var row in vehicleRows)
            BundleTableReader.RequireFields(row, "workshop vehicle", "Id", "NameKey");

        if (troopRows.Count == 0 || heroRows.Count == 0 || nodeRows.Count == 0
            || castleRows.Count == 0 || vipRows.Count == 0)
        {
            throw new InvalidOperationException("One of the farm source tables is empty.");
        }

        if (refineryLvRows.Count == 0 || refinerySeedRows.Count == 0 || vehicleRows.Count == 0)
            throw new InvalidOperationException("One of the refinery/vehicle source tables is empty.");

        var troops = new List<JsonObject>();
        var seenTroopIds = new HashSet<long>();
        foreach (var row in troopRows)
        {
            if (Int(row, "Series") != 1 || Int(row, "Type") is not (1 or 2 or 3 or 4) || Int(row, "Capacity") <= 0)
                continue;
            var troopId = Int(row, "Id");
            if (!seenTroopIds.Add(troopId))
                throw new InvalidOperationException($"Duplicate marchable troop id {troopId}.");
            troops.Add(new JsonObject
            {
                ["id"] = troopId,
                ["type"] = Int(row, "Type"),
                ["rank"] = Int(row, "Rank"),
                ["series"] = Int(row, "Series"),
                ["load"] = Int(row, "Capacity"),
                ["time"] = Int(row, "TimeCost"),
                ["power"] = Int(row, "Power"),
                ["speed"] = Int(row, "Speed")
            });
        }

        if (troops.Count == 0)
            throw new InvalidOperationException("No marchable troops (Series 1, families 1-4, Capacity > 0) were found.");
        troops.Sort((a, b) =>
        {
            var byType = a["type"]!.GetValue<long>().CompareTo(b["type"]!.GetValue<long>());
            if (byType != 0) return byType;
            var byRank = a["rank"]!.GetValue<long>().CompareTo(b["rank"]!.GetValue<long>());
            return byRank != 0 ? byRank : a["id"]!.GetValue<long>().CompareTo(b["id"]!.GetValue<long>());
        });

        var heroes = new List<JsonObject>();
        var seenHeroIds = new HashSet<long>();
        foreach (var row in heroRows)
        {
            var heroId = Int(row, "HeroId");
            if (!seenHeroIds.Add(heroId))
                throw new InvalidOperationException($"Duplicate hero id {heroId}.");
            heroes.Add(new JsonObject
            {
                ["id"] = heroId,
                ["type"] = Int(row, "HeroType"),
                ["quality"] = Int(row, "HeroQuality")
            });
        }

        heroes.Sort((a, b) => a["id"]!.GetValue<long>().CompareTo(b["id"]!.GetValue<long>()));

        var nodes = new List<JsonObject>();
        var seenNodeIds = new HashSet<long>();
        foreach (var row in nodeRows)
        {
            if (Int(row, "Type") is not (1 or 2 or 3 or 4) || Int(row, "Level") > 7)
                continue;
            var configId = Int(row, "Id");
            if (!seenNodeIds.Add(configId))
                throw new InvalidOperationException($"Duplicate world-resource node id {configId}.");
            nodes.Add(new JsonObject
            {
                ["configId"] = configId,
                ["type"] = Int(row, "Type"),
                ["level"] = Int(row, "Level"),
                ["stock"] = Int(row, "ResourceCount"),
                ["hourly"] = Int(row, "HourGet"),
                ["requestScience"] = Int(row, "RequestScience")
            });
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException("No farmable world-resource nodes (types 1-4, levels 1-7) were found.");
        nodes.Sort((a, b) =>
        {
            var byType = a["type"]!.GetValue<long>().CompareTo(b["type"]!.GetValue<long>());
            if (byType != 0) return byType;
            var byLevel = a["level"]!.GetValue<long>().CompareTo(b["level"]!.GetValue<long>());
            return byLevel != 0 ? byLevel : a["configId"]!.GetValue<long>().CompareTo(b["configId"]!.GetValue<long>());
        });

        var slots = castleRows
            .Select(row => new JsonObject
            {
                ["castle"] = Int(row, "CastleLv"),
                ["slots"] = Int(row, "QueueNum"),
                ["capacity"] = Int(row, "TroopCapacity")
            })
            .OrderBy(slot => slot["castle"]!.GetValue<long>())
            .ToList();
        var vip = vipRows
            .Select(row => new JsonObject
            {
                ["level"] = Int(row, "Level"),
                ["slots"] = Int(row, "Queue")
            })
            .OrderBy(row => row["level"]!.GetValue<long>())
            .ToList();

        // The consumer indexes costs[level - 1] positionally, so the levels
        // must be a contiguous 1..N sequence with a positive cost each:
        // silently dropping a zero-cost middle level would charge every
        // higher level the next level's cost.
        var refineryLvOrdered = refineryLvRows.OrderBy(row => Int(row, "Lv")).ToList();
        if (refineryLvOrdered.Count == 0 ||
            !refineryLvOrdered.Select(row => Int(row, "Lv"))
                .SequenceEqual(Enumerable.Range(1, refineryLvOrdered.Count).Select(i => (long)i)) ||
            refineryLvOrdered.Any(row => Int(row, "Castexp") <= 0))
        {
            throw new InvalidOperationException(
                "Refinery level rows are not a contiguous 1..N sequence with positive costs: " +
                $"[{string.Join(", ", refineryLvOrdered.Select(row => $"{Int(row, "Lv")}={Int(row, "Castexp")}"))}].");
        }

        var refineryCosts = refineryLvOrdered.Select(row => Int(row, "Castexp")).ToList();

        var refinerySeeds = new List<JsonObject>();
        var seenSeedIds = new HashSet<long>();
        foreach (var row in refinerySeedRows)
        {
            var seedId = Int(row, "Id");
            if (!seenSeedIds.Add(seedId))
                throw new InvalidOperationException($"Duplicate refinery seed id {seedId}.");
            refinerySeeds.Add(new JsonObject
            {
                ["seedId"] = seedId,
                ["itemId"] = Int(row, "Itemid")
            });
        }

        refinerySeeds.Sort((a, b) => a["seedId"]!.GetValue<long>().CompareTo(b["seedId"]!.GetValue<long>()));

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));
        var specialVehicles = new List<JsonObject>();
        var seenVehicleIds = new HashSet<long>();
        foreach (var row in vehicleRows)
        {
            var vehicleId = Int(row, "Id");
            if (!seenVehicleIds.Add(vehicleId))
                throw new InvalidOperationException($"Duplicate workshop vehicle id {vehicleId}.");
            var nameKeys = BundleTableReader.GetStringList(row, "NameKey");
            var name = nameKeys.Count > 0 ? PooledStringTable.Resolve(strings, nameKeys[0] ?? string.Empty) : string.Empty;
            if (name.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Workshop vehicle {vehicleId} has no resolvable English name: [{string.Join(", ", nameKeys)}].");
            }

            specialVehicles.Add(new JsonObject
            {
                ["id"] = vehicleId,
                ["name"] = name
            });
        }

        specialVehicles.Sort((a, b) => a["id"]!.GetValue<long>().CompareTo(b["id"]!.GetValue<long>()));

        JsonArray ToArray(List<JsonObject> items) =>
            new(items.Select(item => (JsonNode)item).ToArray());

        var resourceTypes = new JsonObject
        {
            ["1"] = "food",
            ["2"] = "wood",
            ["3"] = "steel",
            ["4"] = "oil"
        };
        var payload = new JsonObject
        {
            ["source"] = "Doomsday: Last Survivors game config (hero, troop, world_resource, city_castle_lv, vip, troopequip_farm_lv, troopequip_farm_seed, workshop_vehicle)",
            ["max_farm_node_resource_stock"] = 1_320_000,
            ["resource_types"] = resourceTypes,
            ["troops"] = ToArray(troops),
            ["heroes"] = ToArray(heroes),
            ["nodes"] = ToArray(nodes),
            ["slots"] = ToArray(slots),
            ["vip"] = ToArray(vip),
            ["refineryLevelExpCosts"] = new JsonArray(refineryCosts.Select(cost => (JsonNode)JsonValue.Create(cost)).ToArray()),
            ["refinerySeeds"] = ToArray(refinerySeeds),
            ["specialVehicles"] = ToArray(specialVehicles)
        };
        return Write(outputPath, payload,
            $"Exported {troops.Count} troops, {heroes.Count} heroes, {nodes.Count} nodes, " +
            $"{slots.Count} castle levels, {vip.Count} vip levels, {refineryCosts.Count} refinery costs, " +
            $"{refinerySeeds.Count} refinery seeds and {specialVehicles.Count} special vehicles to {outputPath}");
    }

    // ----------------------------------------------------------- trading post

    /// <summary>Port of extract_trading_post_levels.py: CityTradingpostLv rows.</summary>
    public static string ExtractTradingPostLevels(string bundleDirectory, string outputPath)
    {
        var rows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_city_tradingpost_lv_*.ab"));
        foreach (var row in rows)
        {
            BundleTableReader.RequireFields(row, "trading-post",
                "CityTradingpostLv", "DeliveryLoad", "ReceivingLoad", "TradingTax", "TransportationSpeed", "TradingLoad");
        }

        if (rows.Count == 0)
            throw new InvalidOperationException("The trading-post level table is empty.");

        var levels = new List<JsonObject>();
        var seen = new HashSet<long>();
        foreach (var row in rows)
        {
            var level = Int(row, "CityTradingpostLv");
            if (!seen.Add(level))
                throw new InvalidOperationException($"Duplicate trading-post level {level}.");
            var entry = new JsonObject
            {
                ["level"] = level,
                ["deliveryLoad"] = Int(row, "DeliveryLoad"),
                ["receivingLoad"] = Int(row, "ReceivingLoad"),
                ["tradingTax"] = Int(row, "TradingTax"),
                ["transportationSpeed"] = Int(row, "TransportationSpeed"),
                ["tradingLoad"] = Int(row, "TradingLoad")
            };
            if (level <= 0
                || entry["deliveryLoad"]!.GetValue<long>() < 0
                || entry["receivingLoad"]!.GetValue<long>() < 0
                || entry["tradingTax"]!.GetValue<long>() < 0
                || entry["transportationSpeed"]!.GetValue<long>() < 0
                || entry["tradingLoad"]!.GetValue<long>() < 0)
            {
                throw new InvalidOperationException($"Implausible trading-post row: {entry.ToJsonString()}.");
            }

            levels.Add(entry);
        }

        levels.Sort((a, b) => a["level"]!.GetValue<long>().CompareTo(b["level"]!.GetValue<long>()));
        if (!levels.Select(entry => entry["level"]!.GetValue<long>())
                .SequenceEqual(Enumerable.Range(1, levels.Count).Select(i => (long)i)))
        {
            throw new InvalidOperationException(
                $"Trading-post levels are not a contiguous 1..N sequence: [{string.Join(", ", levels.Select(entry => entry["level"]!.GetValue<long>()))}].");
        }

        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["levels"] = new JsonArray(levels.Select(entry => (JsonNode)entry).ToArray())
        };
        return Write(outputPath, payload,
            $"Exported {levels.Count} trading-post levels to {outputPath}");
    }

    // -------------------------------------------------------------- name book

    /// <summary>Port of extract_name_book.py: hero/troop display names via the pooled strings.</summary>
    public static string ExtractNameBook(string bundleDirectory, string outputPath)
    {
        var heroRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_hero_[0-9]*.ab"));
        var troopRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_troop_[0-9]*.ab"));
        foreach (var row in heroRows)
        {
            if (!row.ContainsKey("HeroId"))
                throw new InvalidOperationException("Unexpected hero row shape; missing HeroId.");
        }

        foreach (var row in troopRows)
        {
            if (!row.ContainsKey("Id"))
                throw new InvalidOperationException("Unexpected troop row shape; missing Id.");
        }

        if (heroRows.Count == 0 || troopRows.Count == 0)
            throw new InvalidOperationException("The hero or troop table is empty.");

        var strings = PooledStringTable.Read(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_string_en_*.ab"));

        string ResolveFirst(params string[] keys)
        {
            foreach (var key in keys)
            {
                var value = PooledStringTable.Resolve(strings, key);
                if (value.Length > 0)
                    return value;
            }

            return string.Empty;
        }

        var heroes = new JsonObject();
        foreach (var row in heroRows.OrderBy(row => Int(row, "HeroId")))
        {
            var heroId = Int(row, "HeroId");
            var name = ResolveFirst($"hero_name{heroId}", $"hero_name_{heroId}");
            if (name.Length > 0)
                heroes[heroId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = name;
        }

        var troops = new JsonObject();
        foreach (var row in troopRows.OrderBy(row => Int(row, "Id")))
        {
            var troopId = Int(row, "Id");
            var name = ResolveFirst($"troop_name{troopId}", $"troop_name_{troopId}");
            if (name.Length > 0)
                troops[troopId.ToString(System.Globalization.CultureInfo.InvariantCulture)] = name;
        }

        if (heroes.Count == 0 || troops.Count == 0)
        {
            throw new InvalidOperationException(
                $"No names resolved from the string table (heroes={heroes.Count}, troops={troops.Count}); " +
                "the key pattern changed and the name book would be wrong.");
        }

        var payload = new JsonObject
        {
            ["heroes"] = heroes,
            ["troops"] = troops
        };
        return Write(outputPath, payload,
            $"Exported {heroes.Count} hero names and {troops.Count} troop names to {outputPath}");
    }

    // ----------------------------------------------------------------- bounty

    /// <summary>Port of extract_bounty_catalog.py: ChickenParam 17/18 + turntable activity.</summary>
    public static string ExtractBountyCatalog(string bundleDirectory, string outputPath)
    {
        const long turntableActivityId = 104053;
        const long turntableActivityType = 42;

        var paramRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_chicken_param_*.ab"));
        var activityRows = BundleTableReader.TableRows(
            BundleTableReader.OneBundle(bundleDirectory, "gameconfig_activity_[0-9]*.ab"));
        foreach (var row in paramRows)
            BundleTableReader.RequireFields(row, "chicken_param", "Id", "Value");
        foreach (var row in activityRows)
            BundleTableReader.RequireFields(row, "activity", "Id", "Type");

        List<long> ParamValues(long paramId)
        {
            foreach (var row in paramRows)
            {
                if (Int(row, "Id") != paramId)
                    continue;
                var values = IntList(row, "Value");
                if (values.Count == 0)
                    throw new InvalidOperationException($"ChickenParam {paramId} carries no values.");
                return values;
            }

            throw new InvalidOperationException($"ChickenParam {paramId} is missing from the chicken_param table.");
        }

        var costRow = ParamValues(17);
        if (costRow.Count < 2 || costRow[0] <= 0 || costRow[1] <= 0)
        {
            throw new InvalidOperationException(
                $"ChickenParam 17 must be [ticket item id, spin cost] > 0, got [{string.Join(", ", costRow)}].");
        }

        var spinsRow = ParamValues(18);
        if (spinsRow.Count < 2 || spinsRow[0] <= 0 || spinsRow[1] < spinsRow[0])
        {
            throw new InvalidOperationException(
                $"ChickenParam 18 must be [min, max] spins with max >= min > 0, got [{string.Join(", ", spinsRow)}].");
        }

        var activity = activityRows.FirstOrDefault(row => Int(row, "Id") == turntableActivityId)
            ?? throw new InvalidOperationException(
                $"Bounty turntable activity {turntableActivityId} is missing from the activity table.");
        if (Int(activity, "Type") != turntableActivityType)
        {
            throw new InvalidOperationException(
                $"Bounty turntable activity {turntableActivityId} changed type to {Int(activity, "Type")}; " +
                "the catalog would point the client at the wrong activity.");
        }

        var payload = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["ticketItemId"] = costRow[0],
            ["spinCost"] = costRow[1],
            ["minSpinsPerRequest"] = spinsRow[0],
            ["maxSpinsPerRequest"] = spinsRow[1],
            ["activityId"] = turntableActivityId,
            ["activityType"] = turntableActivityType
        };
        return Write(outputPath, payload,
            $"Exported bounty catalog (ticket {costRow[0]}, cost {costRow[1]}, spins {spinsRow[0]}..{spinsRow[1]}) to {outputPath}");
    }
}
