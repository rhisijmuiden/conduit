using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;

namespace Conduit.App.ViewModels;

/// <summary>A group in the sidebar and in the group panel. Rebuilt together with the connection tree.</summary>
public sealed partial class GroupViewModel : ObservableObject
{
    public GroupViewModel(ConnectionGroup model, IEnumerable<TreeNodeViewModel> hosts)
    {
        Model = model;
        Hosts = hosts.Select(h => new GroupHostViewModel(h)).ToList();
    }

    public ConnectionGroup Model { get; }

    public Guid Id => Model.Id;

    public string Name => Model.Name;

    public IReadOnlyList<GroupHostViewModel> Hosts { get; }

    public bool HasHosts => Hosts.Count > 0;

    public bool Contains(Guid hostId) => Hosts.Any(h => h.Id == hostId);

    /// <summary>The session of this group that was used last: opening the group brings it back.</summary>
    public SessionTabViewModel? LastSession { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnected), nameof(CountText), nameof(StatusText))]
    private int _connectedCount;

    /// <summary>The group has sessions of its own in the tab strip.</summary>
    [ObservableProperty]
    private bool _hasSessions;

    /// <summary>At least one connection of the group is not open yet.</summary>
    [ObservableProperty]
    private bool _canConnectAll;

    /// <summary>The host selected in the tree is in this group (check mark in the context menu).</summary>
    [ObservableProperty]
    private bool _containsSelected;

    public bool HasConnected => ConnectedCount > 0;

    /// <summary>"2", or "1/2" while something is connected.</summary>
    public string CountText => ConnectedCount > 0 ? $"{ConnectedCount}/{Hosts.Count}" : $"{Hosts.Count}";

    public string StatusText => Loc.Format("Group_Status", ConnectedCount, Hosts.Count);

    public void RefreshText() => OnPropertyChanged(nameof(StatusText));
}

/// <summary>One connection in the group panel.</summary>
public sealed partial class GroupHostViewModel(TreeNodeViewModel node) : ObservableObject
{
    public TreeNodeViewModel Node { get; } = node;

    public Guid Id => Node.Id;

    /// <summary>State of its open session, null when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSession))]
    private SessionState? _state;

    /// <summary>Its session is the one on screen.</summary>
    [ObservableProperty]
    private bool _isCurrent;

    public bool HasSession => State is not null;
}
