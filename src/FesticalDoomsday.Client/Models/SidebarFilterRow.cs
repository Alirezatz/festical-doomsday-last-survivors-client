namespace FesticalDoomsday.Client.Models;

public sealed record SidebarFilterRow(string Key, string Name, int Count,
    string GroupKey = "__all__", int Depth = 0, bool IsGroup = false,
    bool IsAlliance = false, bool IsExpanded = false);
