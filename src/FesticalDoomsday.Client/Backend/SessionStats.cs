namespace FesticalDoomsday.Client.Backend;

/// <summary>One gathered-resource credit from a returning march.</summary>
public sealed record GatherRecord(DateTime AtUtc, uint SubType, ulong Amount, long X, long Y, int SlotIndex);

/// <summary>One observed Power (Might) change of the account.</summary>
public sealed record PowerSample(DateTime AtUtc, ulong Might, long Delta);

/// <summary>One building level-up observed during the session.</summary>
public sealed record UpgradeRecord(DateTime AtUtc, uint BuildingType, uint FromLevel, uint Level, string BuildingName);

/// <summary>One Research Lab technology level-up collected during the session.</summary>
public sealed record ResearchUpgradeRecord(DateTime AtUtc, uint TechId, uint FromLevel, uint Level, string TechName);

/// <summary>One hero level-up observed during the session.</summary>
public sealed record HeroUpgradeRecord(DateTime AtUtc, ulong HeroId, uint FromLevel, uint Level, string HeroName);

/// <summary>One Alliance Fort claim and the resources the server actually paid.</summary>
public sealed record AllianceFortClaimRecord(DateTime AtUtc, IReadOnlyList<ResourceGrant> Resources);

/// <summary>One technology's donation total from the latest Alliance Technology pass.</summary>
public sealed record AllianceTechDonationRecord(
    DateTime AtUtc, uint TechId, string TechName, uint Level, bool IsSkill, int Count);

/// <summary>Point-in-time copy of everything <see cref="SessionStats"/> tracked.</summary>
public sealed record SessionStatsSnapshot(
    DateTime? ConnectedAtUtc,
    double DurationSeconds,
    bool HasBaseline,
    ulong BaselineMight,
    ulong BaselineFood,
    ulong BaselineWood,
    ulong BaselineSteel,
    ulong BaselineOil,
    ulong GatheredFood,
    ulong GatheredWood,
    ulong GatheredSteel,
    ulong GatheredOil,
    int GatherMarches,
    IReadOnlyList<GatherRecord> RecentGathers,
    IReadOnlyList<PowerSample> PowerSamples,
    IReadOnlyList<UpgradeRecord> Upgrades,
    IReadOnlyList<ResearchUpgradeRecord> ResearchUpgrades,
    IReadOnlyList<HeroUpgradeRecord> HeroUpgrades,
    int AllianceFortClaimCount,
    IReadOnlyList<ResourceGrant> AllianceFortTotals,
    IReadOnlyList<AllianceFortClaimRecord> RecentAllianceFortClaims,
    IReadOnlyList<AllianceTechDonationRecord> AllianceTechDonations);

/// <summary>
/// Per-session statistics of one account, from the moment its first base
/// notice arrives until disconnect: the baseline Power/resources at connect,
/// every Power change the server reports, the resources gathering marches
/// brought home (from their collect-report mails), exact Alliance Fort claim
/// payouts, and building level-ups.
/// Thread-safe; the backend feeds it from the frame thread and reads it from
/// the command thread.
/// </summary>
public sealed class SessionStats
{
    private const int MaxRecentGathers = 50;
    private const int MaxPowerSamples = 100;
    private const int MaxUpgrades = 100;
    private const int MaxResearchUpgrades = 100;
    private const int MaxHeroUpgrades = 100;
    private const int MaxRecentAllianceFortClaims = 100;

    private readonly object _lock = new();
    private DateTime? _connectedAtUtc;
    private bool _hasBaseline;
    private ulong _baselineMight;
    private ulong _baselineFood;
    private ulong _baselineWood;
    private ulong _baselineSteel;
    private ulong _baselineOil;
    private ulong _lastMight;
    private readonly Dictionary<uint, ulong> _gathered = new();
    private int _gatherMarches;
    private readonly List<GatherRecord> _recentGathers = [];
    private readonly List<PowerSample> _powerSamples = [];
    private readonly List<UpgradeRecord> _upgrades = [];
    private readonly List<ResearchUpgradeRecord> _researchUpgrades = [];
    private readonly List<HeroUpgradeRecord> _heroUpgrades = [];
    private readonly Dictionary<(uint ResType, uint SubType), ulong> _allianceFortTotals = new();
    private readonly List<AllianceFortClaimRecord> _recentAllianceFortClaims = [];
    private int _allianceFortClaimCount;
    private readonly List<AllianceTechDonationRecord> _allianceTechDonations = [];

    /// <summary>Forget everything (disconnect / fresh session).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _connectedAtUtc = null;
            _hasBaseline = false;
            _baselineMight = 0;
            _baselineFood = 0;
            _baselineWood = 0;
            _baselineSteel = 0;
            _baselineOil = 0;
            _lastMight = 0;
            _gathered.Clear();
            _gatherMarches = 0;
            _recentGathers.Clear();
            _powerSamples.Clear();
            _upgrades.Clear();
            _researchUpgrades.Clear();
            _heroUpgrades.Clear();
            _allianceFortTotals.Clear();
            _recentAllianceFortClaims.Clear();
            _allianceFortClaimCount = 0;
            _allianceTechDonations.Clear();
        }
    }

    /// <summary>Start a new pass; its successful donations replace the prior pass in the statistics.</summary>
    public void BeginAllianceTechPass()
    {
        lock (_lock)
            _allianceTechDonations.Clear();
    }

    /// <summary>Aggregate successful donation chances by technology for the latest pass.</summary>
    public void NoteAllianceTechDonation(
        uint techId, string techName, uint level, bool isSkill, uint count, DateTime nowUtc)
    {
        if (count == 0)
            return;

        lock (_lock)
        {
            var index = _allianceTechDonations.FindIndex(donation =>
                donation.TechId == techId && donation.IsSkill == isSkill);
            if (index < 0)
            {
                _allianceTechDonations.Add(new AllianceTechDonationRecord(
                    nowUtc, techId, techName, level, isSkill, (int)Math.Min(count, int.MaxValue)));
                return;
            }

            var existing = _allianceTechDonations[index];
            var added = (int)Math.Min(count, int.MaxValue);
            _allianceTechDonations[index] = existing with
            {
                Level = level,
                Count = existing.Count > int.MaxValue - added
                    ? int.MaxValue
                    : existing.Count + added
            };
        }
    }

    /// <summary>
    /// Fold one base notice in: the first one of the session fixes the
    /// baseline every growth figure is measured against; later ones record
    /// Power changes.
    /// </summary>
    public void NotePlayerBase(PlayerBaseInfo info, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (!_hasBaseline)
            {
                _hasBaseline = true;
                _connectedAtUtc = nowUtc;
                _baselineMight = info.Might;
                _baselineFood = info.Food;
                _baselineWood = info.Wood;
                _baselineSteel = info.Steel;
                _baselineOil = info.Oil;
                _lastMight = info.Might;
                _powerSamples.Add(new PowerSample(nowUtc, info.Might, 0));
                return;
            }

            if (info.Might == _lastMight)
                return;

            var delta = unchecked((long)info.Might) - unchecked((long)_lastMight);
            _lastMight = info.Might;
            _powerSamples.Add(new PowerSample(nowUtc, info.Might, delta));
            if (_powerSamples.Count > MaxPowerSamples)
                _powerSamples.RemoveAt(0);
        }
    }

    /// <summary>
    /// Credit one returning march: every basic-resource reward it brought,
    /// under its resource subtype. Marches without any creditable reward do
    /// not count.
    /// </summary>
    public void NoteGatherMarch(
        IReadOnlyList<ResourceGrant> rewards,
        long x,
        long y,
        int slotIndex,
        DateTime nowUtc)
    {
        var credited = rewards
            .Where(reward => reward.ResType == Protocol.BasicResourceType && reward.Value > 0)
            .ToList();
        if (credited.Count == 0)
            return;

        lock (_lock)
        {
            _gatherMarches++;
            foreach (var reward in credited)
            {
                var total = _gathered.GetValueOrDefault(reward.SubType);
                _gathered[reward.SubType] =
                    total > ulong.MaxValue - reward.Value ? ulong.MaxValue : total + reward.Value;
                _recentGathers.Add(new GatherRecord(nowUtc, reward.SubType, reward.Value, x, y, slotIndex));
            }

            while (_recentGathers.Count > MaxRecentGathers)
                _recentGathers.RemoveAt(0);
        }
    }

    /// <summary>Record the exact resources returned by one successful Alliance Fort claim.</summary>
    public void NoteAllianceFortClaim(IReadOnlyList<ResourceGrant> rewards, DateTime nowUtc)
    {
        var credited = rewards
            .Where(reward => reward.Value > 0)
            .Select(reward => new ResourceGrant
            {
                ResType = reward.ResType,
                SubType = reward.SubType,
                Value = reward.Value
            })
            .ToArray();
        if (credited.Length == 0)
            return;

        lock (_lock)
        {
            if (_allianceFortClaimCount < int.MaxValue)
                _allianceFortClaimCount++;

            foreach (var reward in credited)
            {
                var key = (reward.ResType, reward.SubType);
                var total = _allianceFortTotals.GetValueOrDefault(key);
                _allianceFortTotals[key] =
                    total > ulong.MaxValue - reward.Value ? ulong.MaxValue : total + reward.Value;
            }

            _recentAllianceFortClaims.Add(new AllianceFortClaimRecord(nowUtc, credited));
            if (_recentAllianceFortClaims.Count > MaxRecentAllianceFortClaims)
                _recentAllianceFortClaims.RemoveAt(0);
        }
    }

    /// <summary>Record one building level-up (fromLevel 0 = newly placed building).</summary>
    public void NoteUpgrade(uint buildingType, uint fromLevel, uint level, string buildingName, DateTime nowUtc)
    {
        lock (_lock)
        {
            _upgrades.Add(new UpgradeRecord(nowUtc, buildingType, fromLevel, level, buildingName));
            while (_upgrades.Count > MaxUpgrades)
                _upgrades.RemoveAt(0);
        }
    }

    /// <summary>
    /// Record one collected research level-up. The same collection is reported
    /// by both the deal reply and the following tech notice, so a repeated
    /// note for the same technology at the same level is dropped.
    /// </summary>
    public void NoteResearchUpgrade(uint techId, uint fromLevel, uint level, string techName, DateTime nowUtc)
    {
        lock (_lock)
        {
            var last = _researchUpgrades.LastOrDefault(record => record.TechId == techId);
            if (last is not null && last.Level >= level)
                return;
            _researchUpgrades.Add(new ResearchUpgradeRecord(nowUtc, techId, fromLevel, level, techName));
            while (_researchUpgrades.Count > MaxResearchUpgrades)
                _researchUpgrades.RemoveAt(0);
        }
    }

    /// <summary>Record one hero level-up.</summary>
    public void NoteHeroUpgrade(ulong heroId, uint fromLevel, uint level, string heroName, DateTime nowUtc)
    {
        lock (_lock)
        {
            _heroUpgrades.Add(new HeroUpgradeRecord(nowUtc, heroId, fromLevel, level, heroName));
            while (_heroUpgrades.Count > MaxHeroUpgrades)
                _heroUpgrades.RemoveAt(0);
        }
    }

    public SessionStatsSnapshot Snapshot(DateTime nowUtc)
    {
        lock (_lock)
        {
            return new SessionStatsSnapshot(
                _connectedAtUtc,
                _connectedAtUtc is { } since ? Math.Max(0, (nowUtc - since).TotalSeconds) : 0,
                _hasBaseline,
                _baselineMight,
                _baselineFood,
                _baselineWood,
                _baselineSteel,
                _baselineOil,
                _gathered.GetValueOrDefault(Protocol.FoodSubType),
                _gathered.GetValueOrDefault(Protocol.WoodSubType),
                _gathered.GetValueOrDefault(Protocol.SteelSubType),
                _gathered.GetValueOrDefault(Protocol.OilSubType),
                _gatherMarches,
                _recentGathers.ToArray(),
                _powerSamples.ToArray(),
                _upgrades.ToArray(),
                _researchUpgrades.ToArray(),
                _heroUpgrades.ToArray(),
                _allianceFortClaimCount,
                _allianceFortTotals
                    .OrderBy(pair => pair.Key.ResType)
                    .ThenBy(pair => pair.Key.SubType)
                    .Select(pair => new ResourceGrant
                    {
                        ResType = pair.Key.ResType,
                        SubType = pair.Key.SubType,
                        Value = pair.Value
                    })
                    .ToArray(),
                _recentAllianceFortClaims.ToArray(),
                _allianceTechDonations.ToArray());
        }
    }
}
