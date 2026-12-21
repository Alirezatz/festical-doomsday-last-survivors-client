using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Backend;

public sealed record GrowUpHeroUse(HeroRecord Hero, ItemDefinition Manual);

public static class GrowUpHeroPlanner
{
    public static bool IsConfirmed(bool useAcknowledged, bool heroUpdateConfirmed) =>
        useAcknowledged && heroUpdateConfirmed;

    public static ulong? ReconcileBagCount(ulong currentCount, ulong countBefore, uint consumed)
    {
        if (currentCount != countBefore)
            return null;
        return countBefore > consumed ? countBefore - consumed : 0;
    }

    public static GrowUpHeroUse? SelectNext(
        IReadOnlyList<HeroRecord> heroes,
        IReadOnlyList<ItemDefinition> manuals,
        IReadOnlyDictionary<uint, ulong> bag,
        IReadOnlySet<ulong>? serverRejectedHeroes = null)
    {
        foreach (var hero in heroes
                     .Where(candidate => serverRejectedHeroes?.Contains(candidate.Id) != true)
                     .OrderBy(candidate => candidate.Level)
                     .ThenBy(candidate => candidate.Exp))
        {
            var manual = manuals
                .Where(candidate =>
                    bag.GetValueOrDefault(candidate.Id) > 0 &&
                    (candidate.TargetHero == 0 || candidate.TargetHero == hero.Id))
                .OrderBy(candidate => candidate.HeroExp)
                .ThenBy(candidate => candidate.TargetHero == 0 ? 0 : 1)
                .ThenBy(candidate => candidate.Id)
                .FirstOrDefault();
            if (manual is not null)
                return new GrowUpHeroUse(hero, manual);
        }

        return null;
    }
}
