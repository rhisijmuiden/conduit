using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.ViewModels;

/// <summary>
/// Groups of connections: the list in the sidebar, the group panel next to the sessions and the order of the tabs.
/// A session belongs to at most one group, the one it was opened or last used from.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<GroupViewModel> Groups { get; } = [];

    /// <summary>
    /// <see cref="Sessions"/> in tab strip order: sessions without a group first, then the groups. A separate list,
    /// because moving an item in <see cref="Sessions"/> would take its native window out of the visual tree.
    /// </summary>
    public ObservableCollection<SessionTabViewModel> Tabs { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditGroupCommand), nameof(DeleteGroupCommand))]
    private GroupViewModel? _selectedGroup;

    /// <summary>The group in the panel next to the sessions, or null when the panel is closed.</summary>
    [ObservableProperty]
    private GroupViewModel? _openGroup;

    /// <summary>The panel comes back after an auto-lock, like the sessions.</summary>
    private Guid? _openGroupBeforeLock;

    // ---------------- editing ----------------

    /// <summary>Starts with what is selected in the tree: that host, or every host in that folder.</summary>
    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private void NewGroup()
    {
        if (_document is not { } document) return;
        var group = new ConnectionGroup();
        var selected = SelectedNode?.SelfAndDescendants().Where(n => n.IsHost).Select(n => n.Id);
        if (!_dialogs.ShowGroup(new GroupEditViewModel(document.Document, group, isNew: true, selected))) return;
        if (!ReferenceEquals(document, _document)) return;
        document.Document.Groups.Add(group);
        GroupsChanged();
        SelectedGroup = FindGroup(group.Id);
    }

    [RelayCommand(CanExecute = nameof(HasGroup))]
    private void EditGroup(GroupViewModel? group)
    {
        if (_document is not { } document || (group ?? SelectedGroup) is not { } target) return;
        if (!_dialogs.ShowGroup(new GroupEditViewModel(document.Document, target.Model, isNew: false))) return;
        if (ReferenceEquals(document, _document)) GroupsChanged();
    }

    [RelayCommand(CanExecute = nameof(HasGroup))]
    private void DeleteGroup(GroupViewModel? group)
    {
        if (_document is not { } document || (group ?? SelectedGroup) is not { } target) return;
        if (!_dialogs.Confirm(Loc.Get("Delete_Title"), Loc.Format("Group_DeleteMessage", target.Name), Loc.Get("Common_Delete"), danger: true)) return;
        if (!ReferenceEquals(document, _document)) return;
        document.Document.Groups.Remove(target.Model);
        GroupsChanged();
    }

    private bool HasGroup(GroupViewModel? group) => IsUnlocked && (group ?? SelectedGroup) is not null;

    /// <summary>Puts the host selected in the tree in the group, or takes it out.</summary>
    [RelayCommand]
    private void ToggleSelectedInGroup(GroupViewModel? group)
    {
        if (_document is null || group is null || SelectedNode is not { IsHost: true } node) return;
        if (group.Model.HostIds.RemoveAll(id => id == node.Id) == 0) group.Model.HostIds.Add(node.Id);
        GroupsChanged();
    }

    private void GroupsChanged()
    {
        MarkDirty();
        RebuildGroups();
    }

    private GroupViewModel? FindGroup(Guid? id) => id is null ? null : Groups.FirstOrDefault(g => g.Id == id);

    /// <summary>After any change in the groups or the tree. Open sessions follow: they keep, change or lose their group.</summary>
    private void RebuildGroups()
    {
        var open = OpenGroup?.Id;
        var selected = SelectedGroup?.Id;
        var last = new Dictionary<Guid, SessionTabViewModel?>();
        foreach (var group in Groups) last.TryAdd(group.Id, group.LastSession);
        Groups.Clear();
        if (_document is { } document)
        {
            var nodes = new Dictionary<Guid, TreeNodeViewModel>();
            foreach (var node in AllNodes().Where(n => n.IsHost)) nodes.TryAdd(node.Id, node);
            foreach (var model in document.Document.Groups)
            {
                var hosts = model.HostIds.Distinct().Select(id => nodes.GetValueOrDefault(id)).OfType<TreeNodeViewModel>();
                Groups.Add(new GroupViewModel(model, hosts) { LastSession = last.GetValueOrDefault(model.Id) });
            }
        }
        OpenGroup = FindGroup(open);
        SelectedGroup = FindGroup(selected);
        foreach (var tab in Sessions)
        {
            var group = FindGroup(tab.GroupId);
            tab.SetGroup(group is not null && group.Contains(tab.HostId) ? group : null);
        }
        if (OpenGroup is { } g) AdoptSessions(g);
        ArrangeTabs();
        UpdateGroupState();
        MarkSelectedHost();
    }

    partial void OnSelectedNodeChanged(TreeNodeViewModel? value) => MarkSelectedHost();

    private void MarkSelectedHost()
    {
        foreach (var group in Groups)
            group.ContainsSelected = SelectedNode is { IsHost: true } node && group.Contains(node.Id);
    }

    // ---------------- panel ----------------

    /// <summary>Double click on a group: shows its connections next to the sessions. Does not connect anything.</summary>
    [RelayCommand]
    private void ShowGroup(GroupViewModel? group)
    {
        if (group is null || IsLocked) return;
        OpenGroup = group;
        CurrentPage = ShellPage.Sessions;
        AdoptSessions(group);
        ArrangeTabs();
        if (ActiveSession?.GroupId != group.Id)
        {
            var last = group.LastSession is { } l && l.GroupId == group.Id && Sessions.Contains(l) ? l : null;
            ActivateSession(last ?? Tabs.FirstOrDefault(t => t.GroupId == group.Id));
        }
        UpdateGroupState();
    }

    /// <summary>The group name in the tab strip.</summary>
    [RelayCommand]
    private void ShowGroupOfTab(SessionTabViewModel? tab) => ShowGroup(FindGroup(tab?.GroupId));

    [RelayCommand]
    private void CloseGroupPanel() => OpenGroup = null;

    /// <summary>Click on a connection in the panel: switches to its session, or connects when there is none.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenGroupHostAsync(GroupHostViewModel? row)
    {
        if (row is null || OpenGroup is not { } group || IsLocked) return;
        if (SessionFor(group, row.Id) is not { } tab)
        {
            await ConnectAsync(row.Node, group);
            return;
        }
        // Never a second one: signing in twice with the same account throws the first session off a Windows server.
        if (tab.GroupId != group.Id)
        {
            tab.SetGroup(group);
            ArrangeTabs();
        }
        ActivateSession(tab);
        UpdateGroupState();
    }

    [RelayCommand]
    private void CloseGroupHost(GroupHostViewModel? row)
    {
        if (row is not null && OpenGroup is { } group && SessionFor(group, row.Id) is { } tab) CloseSession(tab);
    }

    /// <summary>More connections than this at once is rarely meant: ask first.</summary>
    internal const int ConnectAllLimit = 10;

    /// <summary>
    /// Opens every connection of the group that is not open yet, one after the other so password questions do not pile
    /// up. Does not wait until they are connected. Stops when the user closes the panel or one of the new sessions.
    /// </summary>
    [RelayCommand]
    private async Task ConnectGroupAsync()
    {
        if (OpenGroup is not { } start || _document is not { } document) return;
        var missing = start.Hosts.Where(h => SessionFor(start, h.Id) is null).Select(h => h.Id).ToList();
        if (missing.Count > ConnectAllLimit && !_dialogs.Confirm(Loc.Get("Group_ConnectAll"),
                Loc.Format("Group_ConnectMany", missing.Count, start.Name), Loc.Get("Group_ConnectAll"))) return;
        if (!ReferenceEquals(document, _document)) return;

        // Hosts without a stored password now. When an answer for another host fills their slot along the way, that
        // password would go to an address the user has not seen in a question yet.
        var unasked = missing.Where(id => NeedsPassword(document.Document, id)).ToHashSet();
        SessionTabViewModel? first = null;
        foreach (var id in missing)
        {
            // First, because this waits and ConnectAsync below must not. It shows every address, so for a file from a
            // server the question about a new destination has been answered here.
            if (!await CheckAccountsAsync(document, id)) break;
            // Looked up again every time: the group can change while this runs.
            if (OpenGroup is not { } group || group.Id != start.Id) break;
            if (group.Hosts.FirstOrDefault(h => h.Id == id) is not { } row || SessionFor(group, id) is not null) continue;
            if (document.Document.Server is null && unasked.Contains(id) && !NeedsPassword(document.Document, id) && !ConfirmNewDestination(document.Document, id)) break;
            if (!ReferenceEquals(document, _document)) break;

            var connecting = ConnectAsync(row.Node, group);   // returns at its first wait, after any password question
            if (connecting.IsFaulted) await connecting;
            if (!ReferenceEquals(document, _document)) break;   // locked meanwhile
            var opened = SessionFor(group, id);
            first ??= opened;
            // No address: the user has been told, go on. Otherwise the password question was cancelled: stop asking.
            if (opened is null && !string.IsNullOrWhiteSpace(row.Node.Address)) break;
            // The native window of a session is created while its tab is on screen, so let that happen first.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!ReferenceEquals(document, _document) || (opened is not null && !Sessions.Contains(opened))) break;
        }
        if (first is not null && IsUnlocked && Sessions.Contains(first)) ActivateSession(first);
    }

    private static bool NeedsPassword(ConnectionDocument doc, Guid hostId)
    {
        if (doc.FindHost(hostId) is null) return false;
        var c = ConnectionResolver.Resolve(doc, hostId);
        return c.Credentials.MustPrompt || c.Gateway is { Enabled: true, Credentials.MustPrompt: true };
    }

    private bool ConfirmNewDestination(ConnectionDocument doc, Guid hostId)
    {
        var c = ConnectionResolver.Resolve(doc, hostId);
        var address = HostAddress.Display(c.Address, c.Port);
        if (c.Gateway.Enabled) address += $" ({HostAddress.Display(c.Gateway.Host, c.Gateway.Port)})";
        return _dialogs.Confirm(Loc.Get("Connect_Title"),
            Loc.Format("Group_UseSaved", DisplayText.Clean(c.Host.Name), DisplayText.Clean(address, 500)), Loc.Get("Tree_Connect"));
    }

    [RelayCommand]
    private void CloseGroupSessions()
    {
        if (OpenGroup is not { } group || IsLocked) return;
        var id = group.Id;
        var count = Sessions.Count(t => t.GroupId == id);
        if (count == 0 || !_dialogs.Confirm(Loc.Get("Group_CloseTitle"),
                Loc.Format("Group_CloseMessage", Loc.Plural("Count_OpenSession", count), group.Name), Loc.Get("Group_CloseConfirm"))) return;
        if (IsLocked) return;
        foreach (var tab in Sessions.Where(t => t.GroupId == id).ToList()) CloseSession(tab);
    }

    // ---------------- sessions ----------------

    /// <summary>The open session of a host, preferably the one in this group.</summary>
    private SessionTabViewModel? SessionFor(GroupViewModel group, Guid hostId) =>
        Tabs.FirstOrDefault(t => t.HostId == hostId && t.GroupId == group.Id) ?? Tabs.FirstOrDefault(t => t.HostId == hostId);

    /// <summary>Sessions that were opened from the tree join the group once it is opened.</summary>
    private void AdoptSessions(GroupViewModel group)
    {
        foreach (var tab in Sessions)
            if (tab.GroupId is null && group.Contains(tab.HostId))
                tab.SetGroup(group);
    }

    /// <summary>Brings <see cref="Tabs"/> in line with <see cref="Sessions"/> and their groups, with as few moves as possible.</summary>
    private void ArrangeTabs()
    {
        var active = ActiveSession;
        // GroupBy keeps the order in which the groups were first opened, and the order of the sessions in a group.
        var wanted = Sessions.GroupBy(t => t.GroupId).OrderBy(g => g.Key is null ? 0 : 1).SelectMany(g => g).ToList();
        for (var i = Tabs.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Tabs[i])) Tabs.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = Tabs.IndexOf(wanted[i]);
            if (at < 0) Tabs.Insert(i, wanted[i]);
            else if (at != i) Tabs.Move(at, i);
            wanted[i].IsFirstInGroup = wanted[i].GroupId is { } id && (i == 0 || wanted[i - 1].GroupId != id);
        }
        // The tab strip can drop its selection while tabs move.
        if (active is not null && Sessions.Contains(active)) ActiveSession = active;
    }

    /// <summary>The tab to show after closing the one at <paramref name="index"/>: a neighbour, first of the same group.</summary>
    private SessionTabViewModel? NeighbourOf(int index, Guid? groupId)
    {
        if (Tabs.Count == 0) return null;
        var next = index < Tabs.Count ? Tabs[index] : null;
        var previous = index > 0 ? Tabs[index - 1] : null;
        if (next?.GroupId != groupId && previous is not null && previous.GroupId == groupId) return previous;
        return next ?? previous;
    }

    /// <summary>Which connections of the groups are open, connected and on screen.</summary>
    private void UpdateGroupState()
    {
        if (Groups.Count == 0) return;
        var byHost = Sessions.ToLookup(t => t.HostId);
        foreach (var group in Groups)
        {
            // A closed tab still holds its credentials.
            if (group.LastSession is { } last && !Sessions.Contains(last)) group.LastSession = null;
            foreach (var row in group.Hosts)
            {
                var tab = byHost[row.Id].FirstOrDefault(t => t.GroupId == group.Id) ?? byHost[row.Id].FirstOrDefault();
                row.State = tab?.State;
                row.IsCurrent = ActiveSession is { } active && active.HostId == row.Id;
            }
            group.ConnectedCount = group.Hosts.Count(h => h.State == SessionState.Connected);
            group.CanConnectAll = group.Hosts.Any(h => !h.HasSession);
            group.HasSessions = Sessions.Any(t => t.GroupId == group.Id);
        }
    }

    /// <summary>The panel follows the tabs: a session of another group shows that group.</summary>
    private void FollowActiveSession(SessionTabViewModel? tab)
    {
        if (FindGroup(tab?.GroupId) is { } group)
        {
            group.LastSession = tab;
            if (OpenGroup is not null) OpenGroup = group;
        }
        UpdateGroupState();
    }
}
