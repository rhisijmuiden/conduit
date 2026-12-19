namespace Conduit.Core.Model;

/// <summary>
/// Addition: lookup helpers over the folder tree.
/// <para>Lookups walk the tree on every call instead of keeping an index: the model is a set of mutable POCOs that
/// the App edits directly, so an index would need invalidation on every edit. Measured at 5,000 hosts / 500 folders
/// a walk costs a few microseconds and allocates nothing, and lookups only happen on user actions (connect, dialogs).</para>
/// </summary>
public static class DocumentQueries
{
    /// <summary>All folders below the root (depth-first, pre-order). The root itself is not included.</summary>
    public static IEnumerable<Folder> EnumerateFolders(this ConnectionDocument doc) => PreOrder(doc.Root, includeRoot: false);

    /// <summary>All hosts in the document, with the folder that contains them (folders in pre-order, root first).</summary>
    public static IEnumerable<(HostEntry Host, Folder Parent)> EnumerateHosts(this ConnectionDocument doc)
    {
        foreach (var folder in PreOrder(doc.Root, includeRoot: true))
            foreach (var host in folder.Hosts)
                yield return (host, folder);
    }

    /// <summary>Finds a host by id (first match in pre-order), or null.</summary>
    public static HostEntry? FindHost(this ConnectionDocument doc, Guid hostId) => FindHost(doc.Root, hostId);

    /// <summary>Finds a folder by id, including the root.</summary>
    public static Folder? FindFolder(this ConnectionDocument doc, Guid folderId) =>
        doc.Root.Id == folderId ? doc.Root : FindFolder(doc.Root, folderId);

    public static Credential? FindVaultCredential(this ConnectionDocument doc, Guid credentialId)
    {
        foreach (var c in doc.Vault)
            if (c.Id == credentialId)
                return c;
        return null;
    }

    /// <summary>
    /// Number of nodes (folders incl. root, and hosts) that point at each vault credential, through their connection or
    /// gateway credentials. A node that uses the same slot for both counts once. One walk for the whole vault.
    /// </summary>
    public static Dictionary<Guid, int> CountCredentialUsage(this ConnectionDocument doc)
    {
        var counts = new Dictionary<Guid, int>();
        foreach (var folder in PreOrder(doc.Root, includeRoot: true))
        {
            Count(folder.Credentials, folder.Gateway.Credentials);
            foreach (var host in folder.Hosts)
                Count(host.Credentials, host.Gateway.Credentials);
        }
        return counts;

        void Count(CredentialRef connection, CredentialRef gateway)
        {
            var a = connection is { Mode: CredentialMode.Vault, VaultId: { } x } ? x : (Guid?)null;
            var b = gateway is { Mode: CredentialMode.Vault, VaultId: { } y } ? y : (Guid?)null;
            if (a is { } ia) Add(ia);
            if (b is { } ib && b != a) Add(ib);
        }

        void Add(Guid id) => counts[id] = counts.GetValueOrDefault(id) + 1;
    }

    // Recursion depth = folder depth (a handful of levels in practice); no allocations.
    private static HostEntry? FindHost(Folder folder, Guid id)
    {
        foreach (var host in folder.Hosts)
            if (host.Id == id)
                return host;
        foreach (var child in folder.Folders)
            if (FindHost(child, id) is { } found)
                return found;
        return null;
    }

    private static Folder? FindFolder(Folder folder, Guid id)
    {
        foreach (var child in folder.Folders)
        {
            if (child.Id == id)
                return child;
            if (FindFolder(child, id) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Pre-order walk with an explicit stack (a nested yield costs O(depth) per element).</summary>
    internal static IEnumerable<Folder> PreOrder(Folder root, bool includeRoot)
    {
        if (includeRoot)
            yield return root;
        var stack = new Stack<(Folder Folder, int Next)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (folder, next) = stack.Pop();
            if (next >= folder.Folders.Count)
                continue;
            stack.Push((folder, next + 1));
            var child = folder.Folders[next];
            yield return child;
            stack.Push((child, 0));
        }
    }
}
