using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

public class AccountWorkspaceServiceTests
{
    [Fact]
    public void ReconcileVisibleAccounts_PreservesAccountSelection()
    {
        var workspace = new AccountWorkspaceModel();
        var selected = new AccountSession("/tmp/selected.json")
        {
            AccountGroup = "Alpha",
            IsSelected = true
        };
        var hidden = new AccountSession("/tmp/hidden.json")
        {
            AccountGroup = "Beta",
            IsSelected = false
        };
        workspace.Accounts.Add(selected);
        workspace.Accounts.Add(hidden);

        var service = new AccountWorkspaceService();
        workspace.GroupFilter = "Alpha";
        service.ReconcileVisibleAccounts(workspace);

        Assert.Single(workspace.VisibleAccounts);
        Assert.Same(selected, workspace.VisibleAccounts[0]);
        Assert.True(workspace.VisibleAccounts[0].IsSelected);

        workspace.GroupFilter = "Beta";
        service.ReconcileVisibleAccounts(workspace);

        Assert.Single(workspace.VisibleAccounts);
        Assert.Same(hidden, workspace.VisibleAccounts[0]);
        Assert.True(selected.IsSelected);
    }

    [Fact]
    public void ApplySidebarSelection_ClearsSelectionAndSelectsVisibleAccounts()
    {
        var workspace = new AccountWorkspaceModel();
        var account = new AccountSession("/tmp/account.json")
        {
            AccountGroup = "Alpha",
            IsSelected = false
        };
        var outside = new AccountSession("/tmp/outside.json")
        {
            AccountGroup = "Beta",
            IsSelected = true
        };
        workspace.Accounts.Add(account);
        workspace.Accounts.Add(outside);

        var service = new AccountWorkspaceService();
        service.ApplySidebarSelection(workspace,
            new SidebarFilterRow("Alpha", "Alpha", 1, "Alpha", 0, true));

        Assert.True(account.IsSelected);
        Assert.Single(workspace.VisibleAccounts);
        Assert.Same(account, workspace.VisibleAccounts[0]);
        Assert.Equal("Alpha", workspace.GroupFilter);
        Assert.Equal("__all__", workspace.AllianceFilter);
    }

    [Fact]
    public void ApplyGlobalAllianceSelection_KeepsAllianceRowVisible()
    {
        var workspace = new AccountWorkspaceModel();
        workspace.Accounts.Add(new AccountSession("/tmp/global.json")
        {
            GuildKnown = true,
            InGuild = true,
            GuildName = "Alliance"
        });

        var service = new AccountWorkspaceService();
        service.ApplySidebarSelection(workspace,
            new SidebarFilterRow("Alliance", "Alliance", 1, "__all__", 1, false, true));
        service.ReconcileSidebarRows(workspace);

        Assert.Equal("__all__", workspace.GroupFilter);
        Assert.Equal("Alliance", workspace.AllianceFilter);
        Assert.Contains(workspace.SidebarRows,
            row => row.IsAlliance && row.GroupKey == "__all__" && row.Key == "Alliance");
    }

    [Fact]
    public void ReconcileSidebarRows_KeepsRowsForSameAllianceInDifferentGroups()
    {
        var workspace = new AccountWorkspaceModel();
        workspace.Accounts.Add(new AccountSession("/tmp/alpha.json")
        {
            AccountGroup = "Alpha",
            GuildKnown = true,
            InGuild = true,
            GuildName = "Alliance"
        });
        workspace.Accounts.Add(new AccountSession("/tmp/beta.json")
        {
            AccountGroup = "Beta",
            GuildKnown = true,
            InGuild = true,
            GuildName = "Alliance"
        });

        var service = new AccountWorkspaceService();
        workspace.ExpandedGroups.Add("Alpha");
        workspace.ExpandedGroups.Add("Beta");
        workspace.SelectedSidebarKey = "Alpha";
        service.ReconcileSidebarRows(workspace);

        Assert.Contains(workspace.SidebarRows,
            row => row.IsAlliance && row.GroupKey == "Alpha" && row.Key == "Alliance");
        Assert.Contains(workspace.SidebarRows,
            row => row.IsAlliance && row.GroupKey == "Beta" && row.Key == "Alliance");
    }
}
