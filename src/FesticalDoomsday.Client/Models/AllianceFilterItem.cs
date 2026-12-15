namespace FesticalDoomsday.Client.Models;

public sealed record AllianceFilterItem(string Key, string Name, int Count, string GroupKey = "__all__",
    int Depth = 1, bool IsAlliance = true);
