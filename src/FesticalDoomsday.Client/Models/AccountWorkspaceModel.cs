using System.Collections.ObjectModel;

namespace FesticalDoomsday.Client.Models;

public sealed class AccountWorkspaceModel
{
    public ObservableCollection<AccountSession> Accounts { get; } = [];
    public ObservableCollection<AccountSession> VisibleAccounts { get; } = [];
    public ObservableCollection<SidebarFilterRow> SidebarRows { get; } = [];
    public HashSet<string> ExpandedGroups { get; } = [];

    public string GroupFilter { get; set; } = "__all__";
    public string AllianceFilter { get; set; } = "__all__";
    public string SelectedSidebarKey { get; set; } = "__all__";
}
