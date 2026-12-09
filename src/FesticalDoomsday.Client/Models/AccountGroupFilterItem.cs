using System.Collections.ObjectModel;

namespace FesticalDoomsday.Client.Models;

public sealed record AccountGroupFilterItem(string Key, string Name, int Count,
    ObservableCollection<AllianceFilterItem> Alliances, int Depth = 0, bool IsAlliance = false);
