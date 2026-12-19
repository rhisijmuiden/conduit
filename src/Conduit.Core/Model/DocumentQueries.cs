namespace Conduit.Core.Model;

/// <summary>Addition: lookup helpers over the folder tree.</summary>
public static class DocumentQueries
{
    /// <summary>All folders below the root (depth-first, pre-order). The root itself is not included.</summary>
    public static IEnumerable<Folder> EnumerateFolders(this ConnectionDocument doc) => Descendants(doc.Root);

    /// <summary>All hosts in the document, with the folder that contains them.</summary>
    public static IEnumerable<(HostEntry Host, Folder Parent)> EnumerateHosts(this ConnectionDocument doc)
    {
        foreach (var folder in Prepend(doc.Root))
            foreach (var host in folder.Hosts)
                yield return (host, folder);
    }

    // TODO(DevPiet): linear tree walk per lookup; build an index if documents get large.
    public static HostEntry? FindHost(this ConnectionDocument doc, Guid hostId) =>
        doc.EnumerateHosts().Select(x => x.Host).FirstOrDefault(h => h.Id == hostId);

    /// <summary>Finds a folder by id, including the root.</summary>
    public static Folder? FindFolder(this ConnectionDocument doc, Guid folderId) =>
        Prepend(doc.Root).FirstOrDefault(f => f.Id == folderId);

    public static Credential? FindVaultCredential(this ConnectionDocument doc, Guid credentialId) =>
        doc.Vault.FirstOrDefault(c => c.Id == credentialId);

    private static IEnumerable<Folder> Prepend(Folder root) => Descendants(root).Prepend(root);

    private static IEnumerable<Folder> Descendants(Folder folder)
    {
        foreach (var child in folder.Folders)
        {
            yield return child;
            foreach (var grandChild in Descendants(child))
                yield return grandChild;
        }
    }
}
