using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.Core.Model;

namespace Conduit.App.ViewModels;

/// <summary>A folder or host row in the connection tree. Wraps the Core model object directly.</summary>
public sealed partial class TreeNodeViewModel : ObservableObject
{
    private TreeNodeViewModel(object model, TreeNodeViewModel? parent)
    {
        Model = model;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        Refresh();
    }

    public object Model { get; }

    public Folder? Folder => Model as Folder;

    public HostEntry? Host => Model as HostEntry;

    public bool IsFolder => Model is Folder;

    public bool IsHost => Model is HostEntry;

    public TreeNodeViewModel? Parent { get; }

    /// <summary>Nesting level, 0 for top-level rows. Drives the row indent.</summary>
    public int Depth { get; }

    public Guid Id => Model switch { Folder f => f.Id, HostEntry h => h.Id, _ => Guid.Empty };

    public ObservableCollection<TreeNodeViewModel> Children { get; } = [];

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editName = string.Empty;

    /// <summary>At least one open session for this host.</summary>
    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private Protocol _protocol;

    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>This node switches the RD Gateway on itself (shows the amber GW marker).</summary>
    [ObservableProperty]
    private bool _hasGateway;

    public static TreeNodeViewModel ForFolder(Folder folder, TreeNodeViewModel? parent)
    {
        var node = new TreeNodeViewModel(folder, parent);
        foreach (var child in folder.Folders) node.Children.Add(ForFolder(child, node));
        foreach (var host in folder.Hosts) node.Children.Add(ForHost(host, node));
        return node;
    }

    public static TreeNodeViewModel ForHost(HostEntry host, TreeNodeViewModel? parent) => new(host, parent);

    /// <summary>Re-reads display values from the model (after the properties dialog).</summary>
    public void Refresh()
    {
        switch (Model)
        {
            case Folder f:
                Name = f.Name;
                HasGateway = f.Gateway.Mode == GatewayMode.On;
                break;
            case HostEntry h:
                Name = h.Name;
                Protocol = h.Protocol;
                Address = h.Address;
                HasGateway = h.Protocol == Protocol.Rdp && h.Gateway.Mode == GatewayMode.On;
                break;
        }
    }

    public void SetModelName(string name)
    {
        switch (Model)
        {
            case Folder f: f.Name = name; break;
            case HostEntry h: h.Name = name; break;
        }
        Name = name;
    }

    /// <summary>This node and everything below it, pre-order (explicit stack: a nested yield costs O(depth) per node).</summary>
    public IEnumerable<TreeNodeViewModel> SelfAndDescendants()
    {
        yield return this;
        var stack = new Stack<(TreeNodeViewModel Node, int Next)>();
        stack.Push((this, 0));
        while (stack.Count > 0)
        {
            var (node, next) = stack.Pop();
            if (next >= node.Children.Count) continue;
            stack.Push((node, next + 1));
            var child = node.Children[next];
            yield return child;
            stack.Push((child, 0));
        }
    }
}
