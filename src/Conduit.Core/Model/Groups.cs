namespace Conduit.Core.Model;

/// <summary>
/// Connections that belong together, such as an application server and its database server. A group only points at
/// hosts: they keep their place in the folder tree and can be in more than one group.
/// </summary>
public sealed class ConnectionGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>Hosts in the order they are shown. An id without a host is ignored.</summary>
    public List<Guid> HostIds { get; set; } = [];
}

public static class GroupQueries
{
    /// <summary>The hosts of a group in group order. Unknown and repeated ids are skipped. One walk over the tree.</summary>
    public static List<HostEntry> HostsOf(this ConnectionDocument doc, ConnectionGroup group)
    {
        var wanted = group.HostIds.ToHashSet();
        var found = new Dictionary<Guid, HostEntry>(wanted.Count);
        foreach (var (host, _) in doc.EnumerateHosts())
            if (wanted.Contains(host.Id))
                found.TryAdd(host.Id, host);
        var hosts = new List<HostEntry>(found.Count);
        foreach (var id in group.HostIds)
            if (found.Remove(id, out var host))
                hosts.Add(host);
        return hosts;
    }

    /// <summary>Takes deleted hosts out of every group. Groups that become empty stay.</summary>
    public static void RemoveFromGroups(this ConnectionDocument doc, IReadOnlySet<Guid> hostIds)
    {
        foreach (var group in doc.Groups)
            group.HostIds.RemoveAll(hostIds.Contains);
    }
}
