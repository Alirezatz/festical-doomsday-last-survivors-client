using System.Text.Json;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The Bounty (EatChicken) turntable economy of the game, cut from
/// <c>gameconfig_chicken_param</c> (ids 17/18) and the activity table, and
/// embedded in the client as <c>Assets/bounty_catalog.json</c>. A copy
/// refreshed by Update Client from the installed game client wins over the
/// embedded snapshot; the compiled fallbacks below are the last resort.
/// </summary>
public static class BountyCatalog
{
    private sealed record BountyData(
        uint TicketItemId,
        ulong SpinCost,
        uint MinSpinsPerRequest,
        uint MaxSpinsPerRequest,
        uint ActivityId);

    /// <summary>Compiled fallbacks (the values of the inspected game client).</summary>
    private static readonly BountyData Fallback = new(
        TicketItemId: 100070,
        SpinCost: 100,
        MinSpinsPerRequest: 1,
        MaxSpinsPerRequest: 5,
        ActivityId: 104053);

    private static readonly BountyData Loaded = Load();

    /// <summary>Bounty Ticket item id (<c>item_chicken_coin_turntable</c>).</summary>
    public static uint TicketItemId => Loaded.TicketItemId;

    /// <summary>Bounty Tickets one turntable spin costs (ChickenParam 17).</summary>
    public static ulong SpinCost => Loaded.SpinCost;

    /// <summary>The fewest spins one turntable request may ask for (ChickenParam 18).</summary>
    public static uint MinSpinsPerRequest => Loaded.MinSpinsPerRequest;

    /// <summary>The most spins one turntable request may ask for (ChickenParam 18).</summary>
    public static uint MaxSpinsPerRequest => Loaded.MaxSpinsPerRequest;

    /// <summary>The Battle Royale turntable activity id (activity type 42).</summary>
    public static uint ActivityId => Loaded.ActivityId;

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "bounty_catalog.json");

    private static BountyData Load()
    {
        // A table refreshed by Update Client wins over the embedded copy,
        // but a missing, broken or implausible runtime table must not leave
        // the Bounty wheel driving with invented numbers.
        try
        {
            if (File.Exists(RuntimePath))
            {
                var runtime = Parse(File.ReadAllText(RuntimePath));
                if (runtime is not null)
                    return runtime;
            }
        }
        catch (Exception)
        {
            // Fall through to the embedded copy below.
        }

        try
        {
            using var stream = typeof(BountyCatalog).Assembly.GetManifestResourceStream(
                "FesticalDoomsday.Client.Assets.bounty_catalog.json");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                var embedded = Parse(reader.ReadToEnd());
                if (embedded is not null)
                    return embedded;
            }
        }
        catch (Exception)
        {
            // Fall through to the compiled fallbacks below.
        }

        return Fallback;
    }

    private static BountyData? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !TryGetUInt32(root, "ticketItemId", out var ticketItemId) || ticketItemId == 0
            || !TryGetUInt64(root, "spinCost", out var spinCost) || spinCost == 0
            || !TryGetUInt32(root, "minSpinsPerRequest", out var minSpins) || minSpins == 0
            || !TryGetUInt32(root, "maxSpinsPerRequest", out var maxSpins) || maxSpins < minSpins
            || !TryGetUInt32(root, "activityId", out var activityId) || activityId == 0)
        {
            return null;
        }

        return new BountyData(ticketItemId, spinCost, minSpins, maxSpins, activityId);
    }

    private static bool TryGetUInt32(JsonElement root, string name, out uint value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetUInt32(out value);
    }

    private static bool TryGetUInt64(JsonElement root, string name, out ulong value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetUInt64(out value);
    }
}
