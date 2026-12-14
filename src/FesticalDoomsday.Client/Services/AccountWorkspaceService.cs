using System.Collections.ObjectModel;
using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Services;

public sealed class AccountWorkspaceService
{
    public IReadOnlyList<AccountSession> ReconcileVisibleAccounts(AccountWorkspaceModel workspace)
    {
        var next = workspace.Accounts
            .Where(account => MatchesGroup(account, workspace.GroupFilter) &&
                              MatchesAlliance(account, workspace.AllianceFilter))
            .ToArray();

        var nextKeys = next.ToDictionary(account => AccountKey(account), StringComparer.OrdinalIgnoreCase);
        for (var index = workspace.VisibleAccounts.Count - 1; index >= 0; index--)
        {
            if (!nextKeys.ContainsKey(AccountKey(workspace.VisibleAccounts[index])))
                workspace.VisibleAccounts.RemoveAt(index);
        }

        for (var desiredIndex = 0; desiredIndex < next.Length; desiredIndex++)
        {
            var desired = next[desiredIndex];
            var existingIndex = FindAccountIndex(workspace.VisibleAccounts, AccountKey(desired));

            if (existingIndex < 0)
            {
                workspace.VisibleAccounts.Insert(desiredIndex, desired);
            }
            else if (existingIndex != desiredIndex)
            {
                var existing = workspace.VisibleAccounts[existingIndex];
                workspace.VisibleAccounts.RemoveAt(existingIndex);
                workspace.VisibleAccounts.Insert(desiredIndex, existing);
            }
        }

        return workspace.VisibleAccounts;
    }

    public void ReconcileSidebarRows(AccountWorkspaceModel workspace)
    {
        var nextRows = BuildSidebarRows(workspace);

        var desiredKeys = nextRows.Select(RowKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = workspace.SidebarRows.Count - 1; index >= 0; index--)
        {
            if (!desiredKeys.Contains(RowKey(workspace.SidebarRows[index])))
                workspace.SidebarRows.RemoveAt(index);
        }

        for (var desiredIndex = 0; desiredIndex < nextRows.Count; desiredIndex++)
        {
            var desired = nextRows[desiredIndex];
            var existingIndex = FindRowIndex(workspace.SidebarRows, RowKey(desired));

            if (existingIndex < 0)
            {
                workspace.SidebarRows.Insert(desiredIndex, desired);
            }
            else
            {
                workspace.SidebarRows[existingIndex] = desired;
                if (existingIndex != desiredIndex)
                {
                    workspace.SidebarRows.RemoveAt(existingIndex);
                    workspace.SidebarRows.Insert(desiredIndex, desired);
                }
            }
        }
    }

    public void ApplySidebarSelection(AccountWorkspaceModel workspace, SidebarFilterRow row)
    {
        if (row.IsGroup)
        {
            if (row.Key == "__all__")
            {
                workspace.ExpandedGroups.Clear();
                workspace.SelectedSidebarKey = "__all__";
                workspace.GroupFilter = "__all__";
                workspace.AllianceFilter = "__all__";
            }
            else
            {
                workspace.ExpandedGroups.Clear();
                workspace.ExpandedGroups.Add(row.Key);
                workspace.SelectedSidebarKey = row.Key;
                workspace.GroupFilter = row.Key;
                workspace.AllianceFilter = "__all__";
            }
        }
        else if (row.IsAlliance)
        {
            workspace.ExpandedGroups.Clear();
            workspace.ExpandedGroups.Add(row.GroupKey);
            workspace.SelectedSidebarKey = row.Key;
            workspace.GroupFilter = row.GroupKey;
            workspace.AllianceFilter = row.Key;
        }

        ReconcileVisibleAccounts(workspace);
        DeselectAll(workspace);
        foreach (var account in workspace.VisibleAccounts)
            account.IsSelected = true;
    }

    public void SelectAll(AccountWorkspaceModel workspace)
    {
        foreach (var account in workspace.Accounts)
            account.IsSelected = true;
    }

    public void DeselectAll(AccountWorkspaceModel workspace)
    {
        foreach (var account in workspace.Accounts)
            account.IsSelected = false;
    }

    public void InvertSelection(AccountWorkspaceModel workspace)
    {
        foreach (var account in workspace.Accounts)
            account.IsSelected = !account.IsSelected;
    }

    private List<SidebarFilterRow> BuildSidebarRows(AccountWorkspaceModel workspace)
    {
        var rows = new List<SidebarFilterRow>
        {
            new SidebarFilterRow("__all__", "All accounts", workspace.Accounts.Count,
                "__all__", 0, true)
        };

        var showGlobalAllianceRows = workspace.GroupFilter == "__all__" &&
                                     (workspace.SelectedSidebarKey == "__all__" ||
                                      workspace.AllianceFilter != "__all__");
        if (showGlobalAllianceRows)
        {
            var globalAllianceItems = workspace.Accounts
                .Where(account => account.InGuild && !string.IsNullOrWhiteSpace(account.GuildName))
                .GroupBy(account => account.GuildName.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase);

            var noAllianceCount = workspace.Accounts.Count(account => account.GuildKnown && !account.InGuild);
            if (noAllianceCount > 0)
            {
                rows.Add(new SidebarFilterRow("__none__", "No alliance", noAllianceCount,
                    "__all__", 1, false, true));
            }

            foreach (var alliance in globalAllianceItems)
            {
                rows.Add(new SidebarFilterRow(alliance.Key, alliance.Key,
                    alliance.Count(), "__all__", 1, false, true));
            }
        }

        var groupNames = workspace.Accounts
            .Select(account => string.IsNullOrWhiteSpace(account.AccountGroup)
                ? "No Group"
                : account.AccountGroup.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name == "No Group" ? 0 : 1)
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase);

        foreach (var groupName in groupNames)
        {
            var groupKey = groupName == "No Group" ? "__nogroup__" : groupName;
            var groupAccounts = workspace.Accounts
                .Where(account => groupKey == "__nogroup__"
                    ? string.IsNullOrWhiteSpace(account.AccountGroup)
                    : string.Equals(account.AccountGroup, groupKey, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var allianceItems = new List<SidebarFilterRow>();
            var noAllianceCount = groupAccounts.Count(account => account.GuildKnown && !account.InGuild);
            if (noAllianceCount > 0)
            {
                allianceItems.Add(new SidebarFilterRow("__none__", "No alliance",
                    noAllianceCount, groupKey, 1, false, true));
            }

            foreach (var alliance in groupAccounts
                         .Where(account => account.InGuild && !string.IsNullOrWhiteSpace(account.GuildName))
                         .GroupBy(account => account.GuildName.Trim(), StringComparer.OrdinalIgnoreCase)
                         .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                allianceItems.Add(new SidebarFilterRow(alliance.Key, alliance.Key,
                    alliance.Count(), groupKey, 1, false, true));
            }

            var isExpanded = workspace.SelectedSidebarKey != "__all__" &&
                             workspace.ExpandedGroups.Contains(groupKey);
            rows.Add(new SidebarFilterRow(groupKey, groupName, groupAccounts.Length,
                groupKey, 0, true, false, isExpanded));

            if (isExpanded)
            {
                foreach (var alliance in allianceItems)
                    rows.Add(alliance);
            }
        }

        return rows;
    }

    private static bool MatchesGroup(AccountSession account, string groupFilter)
    {
        return groupFilter switch
        {
            "__all__" => true,
            "__nogroup__" => string.IsNullOrWhiteSpace(account.AccountGroup),
            _ => string.Equals(account.AccountGroup, groupFilter, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static bool MatchesAlliance(AccountSession account, string allianceFilter)
    {
        return allianceFilter switch
        {
            "__all__" => true,
            "__none__" => account.GuildKnown && !account.InGuild,
            _ => account.InGuild &&
                 string.Equals(account.GuildName, allianceFilter, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static int FindAccountIndex(ObservableCollection<AccountSession> accounts, string key)
    {
        for (var index = 0; index < accounts.Count; index++)
        {
            if (string.Equals(AccountKey(accounts[index]), key, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }

    private static int FindRowIndex(ObservableCollection<SidebarFilterRow> rows, string key)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if (RowKey(rows[index]) == key)
                return index;
        }
        return -1;
    }

    private static string AccountKey(AccountSession account) => account.CapturePath;

    private static string RowKey(SidebarFilterRow row) =>
        row.IsAlliance ? $"a:{row.GroupKey}:{row.Key}" : $"g:{row.Key}";
}
