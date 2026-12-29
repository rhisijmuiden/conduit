using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Resolution;

namespace Conduit.Server.Access;

/// <summary>Cuts the tree down to what one user may see. Pure: no I/O, and the input is not changed.</summary>
internal static class AccessFilter
{
    /// <summary>The settings of a hidden folder that a visible host inherits.</summary>
    [Flags]
    private enum Needs { None = 0, Credentials = 1, Gateway = 2, GatewayCredentials = 4 }

    /// <summary>
    /// The folders the groups have access to, complete. Folders above them only have an id and a name, plus the
    /// settings that a visible host really inherits from them, so that it connects exactly as in the full tree.
    /// Null = no access to anything.
    /// </summary>
    public static RemoteConnections? Filter(
        RemoteConnections all, IReadOnlyCollection<FolderGrant> grants, IReadOnlySet<Guid> groups, bool isAdmin)
    {
        var visible = Levels(all.Root, grants, groups, isAdmin);
        if (visible.Count == 0)
            return null;

        var doc = all.ToMaster();   // a deep copy: the result shares nothing with the input
        var root = CopyVisible(doc.Root, visible, InheritedFromHidden(doc, visible))!;

        var folders = DocumentQueries.PreOrder(root, includeRoot: true).ToList();
        var usedAccounts = folders.SelectMany(f => f.Hosts.Select(h => (h.Credentials, h.Gateway)).Append((f.Credentials, f.Gateway)))
            .SelectMany(n => new[] { n.Credentials, n.Gateway.Credentials })
            .Where(r => r.Mode == CredentialMode.Vault && r.VaultId is not null)
            .Select(r => r.VaultId!.Value)
            .ToHashSet();
        // Normalised like KnownHost.Host.
        var sshAddresses = folders.SelectMany(f => f.Hosts)
            .Where(h => h.Protocol == Protocol.Ssh)
            .Select(h => (h.Address.Trim().ToLowerInvariant(), h.Port ?? ConnectionResolver.DefaultSshPort))
            .ToHashSet();

        return new RemoteConnections
        {
            DocumentId = all.DocumentId,
            Root = root,
            Accounts = [.. all.Accounts.Where(a => usedAccounts.Contains(a.Id))],
            KnownHosts = [.. doc.KnownHosts.Where(k => sshAddresses.Contains((k.Host, k.Port)))],
        };
    }

    /// <summary>The level on every accessible folder. A grant covers the whole subtree; the highest one wins.</summary>
    internal static Dictionary<Guid, AccessLevel> Levels(
        Folder root, IReadOnlyCollection<FolderGrant> grants, IReadOnlySet<Guid> groups, bool isAdmin)
    {
        var granted = grants.Where(g => groups.Contains(g.GroupId))
            .GroupBy(g => g.FolderId)
            .ToDictionary(g => g.Key, g => g.Max(x => x.Level));
        if (isAdmin)
            granted[root.Id] = AccessLevel.Manage;

        var result = new Dictionary<Guid, AccessLevel>();
        Walk(root, null);
        return result;

        void Walk(Folder folder, AccessLevel? level)
        {
            if (granted.TryGetValue(folder.Id, out var own) && (level is null || own > level))
                level = own;
            if (level is { } l)
                result[folder.Id] = l;
            foreach (var child in folder.Folders)
                Walk(child, level);
        }
    }

    // Resolve walks the tree for every host. Measured with 5,000 hosts: about 40 ms per request, once per 5 minutes per user.
    private static Dictionary<Guid, Needs> InheritedFromHidden(ConnectionDocument doc, Dictionary<Guid, AccessLevel> visible)
    {
        var needs = new Dictionary<Guid, Needs>();
        if (visible.ContainsKey(doc.Root.Id))
            return needs;   // nothing is hidden

        foreach (var (host, parent) in doc.EnumerateHosts())
        {
            if (!visible.ContainsKey(parent.Id))
                continue;
            var resolved = ConnectionResolver.Resolve(doc, host.Id);
            Add(resolved.Credentials.SourceFolderId, Needs.Credentials);
            Add(resolved.Gateway.SourceFolderId, Needs.Gateway);
            // The same object = the gateway uses the connection's account.
            if (!ReferenceEquals(resolved.Gateway.Credentials, resolved.Credentials))
                Add(resolved.Gateway.Credentials?.SourceFolderId, Needs.GatewayCredentials);
        }
        return needs;

        void Add(Guid? folderId, Needs need)
        {
            if (folderId is { } id && !visible.ContainsKey(id))
                needs[id] = needs.GetValueOrDefault(id) | need;
        }
    }

    /// <summary>Null when neither the folder nor anything below it is visible.</summary>
    private static Folder? CopyVisible(Folder folder, Dictionary<Guid, AccessLevel> visible, Dictionary<Guid, Needs> needs)
    {
        if (visible.ContainsKey(folder.Id))
            return folder;   // with its subtree

        var children = folder.Folders.Select(f => CopyVisible(f, visible, needs)).OfType<Folder>().ToList();
        if (children.Count == 0)
            return null;

        var need = needs.GetValueOrDefault(folder.Id);
        var copy = new Folder { Id = folder.Id, Name = folder.Name, Folders = children };
        if (need.HasFlag(Needs.Credentials))
            copy.Credentials = Copy(folder.Credentials);
        if (need.HasFlag(Needs.Gateway))
        {
            copy.Gateway.Mode = folder.Gateway.Mode;
            if (folder.Gateway.Mode == GatewayMode.On)
            {
                copy.Gateway.Host = folder.Gateway.Host;
                copy.Gateway.Port = folder.Gateway.Port;
                copy.Gateway.UseConnectionCredentials = folder.Gateway.UseConnectionCredentials;
                copy.Gateway.BypassForLocal = folder.Gateway.BypassForLocal;
            }
        }
        // Separate from the gateway itself: a gateway below can take its account from here, whatever the mode is.
        if (need.HasFlag(Needs.GatewayCredentials))
            copy.Gateway.Credentials = Copy(folder.Gateway.Credentials);
        return copy;

        static CredentialRef Copy(CredentialRef r) =>
            new() { Mode = r.Mode, VaultId = r.Mode == CredentialMode.Vault ? r.VaultId : null };
    }
}
