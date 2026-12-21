using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Backend;

public sealed record GrowUpResourceItemUse(uint ItemId, uint Count);

public static class GrowUpResourcePlanner
{
    public static string? ResourceKey(uint resourceType, uint resourceId) =>
        resourceType != CityResourceBalances.BaseResourceType
            ? null
            : resourceId switch
            {
                2 => "oil",
                3 => "food",
                4 => "wood",
                5 => "steel",
                _ => null
            };

    public static ulong AvailableAmount(
        string resource,
        IReadOnlyDictionary<uint, ulong> bag,
        IReadOnlyList<ItemDefinition> catalog)
    {
        UInt128 total = 0;
        foreach (var item in catalog)
        {
            if (!item.Usable || !string.Equals(item.Resource, resource, StringComparison.Ordinal))
            {
                continue;
            }

            var count = bag.GetValueOrDefault(item.Id);
            if (count == 0)
                continue;

            var value = (UInt128)item.Amount * count;
            if (value > ulong.MaxValue || total > (UInt128)ulong.MaxValue - value)
                return ulong.MaxValue;
            total += value;
        }

        return (ulong)total;
    }

    public static IReadOnlyList<GrowUpResourceItemUse>? Plan(
        IReadOnlyList<CityResourceDeficit> deficits,
        IReadOnlyDictionary<uint, ulong> bag,
        IReadOnlyList<ItemDefinition> catalog)
    {
        var counts = new Dictionary<uint, ulong>();
        foreach (var deficit in deficits.Where(deficit => deficit.Available < deficit.Required))
        {
            var resource = ResourceKey(deficit.ResourceType, deficit.ResourceId);
            if (resource is null)
                return null;

            var remaining = deficit.Required - deficit.Available;
            var candidates = catalog
                .Where(item => item.Usable &&
                               string.Equals(item.Resource, resource, StringComparison.Ordinal) &&
                               bag.GetValueOrDefault(item.Id) > 0)
                .OrderByDescending(item => item.Amount)
                .ThenBy(item => item.Id)
                .ToArray();

            while (remaining > 0)
            {
                var candidate = candidates.FirstOrDefault(item =>
                    item.Amount <= remaining &&
                    Math.Min(bag.GetValueOrDefault(item.Id), uint.MaxValue) >
                    counts.GetValueOrDefault(item.Id));
                if (candidate is not null)
                {
                    var availableCount = Math.Min(bag.GetValueOrDefault(candidate.Id), uint.MaxValue) -
                                         counts.GetValueOrDefault(candidate.Id);
                    var neededCount = remaining / candidate.Amount;
                    var useCount = Math.Min(availableCount, neededCount);
                    counts[candidate.Id] = counts.GetValueOrDefault(candidate.Id) + useCount;
                    remaining -= useCount * candidate.Amount;
                    continue;
                }

                var overageItem = candidates
                    .Where(item => item.Amount > remaining &&
                                   Math.Min(bag.GetValueOrDefault(item.Id), uint.MaxValue) >
                                   counts.GetValueOrDefault(item.Id))
                    .OrderBy(item => item.Amount)
                    .ThenBy(item => item.Id)
                    .FirstOrDefault();
                if (overageItem is null)
                    return null;

                counts[overageItem.Id] = counts.GetValueOrDefault(overageItem.Id) + 1;
                remaining = 0;
            }
        }

        return counts
            .OrderBy(entry => entry.Key)
            .Select(entry => new GrowUpResourceItemUse(entry.Key, (uint)entry.Value))
            .ToArray();
    }
}
