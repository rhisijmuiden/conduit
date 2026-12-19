using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Serialization;

namespace Conduit.Core.Sharing;

public sealed class ExportOptions
{
    public bool IncludeGateways { get; set; } = true;

    /// <summary>Keep Username (and Domain) on the exported slots.</summary>
    public bool IncludeUsernames { get; set; }

    public bool IncludeNotes { get; set; } = true;

    /// <summary>Folders to export (with their subtree). Null = everything.</summary>
    public ISet<Guid>? FolderIds { get; set; }
}

public sealed record MergeResult(int Added, int Updated, int Removed, int NewEmptySlots);

public static class MasterExport
{
    /// <summary>
    /// Deep copy without secrets. Every vault credential becomes an empty slot (same Id + Name; Username/Domain only
    /// with IncludeUsernames). Inline (Custom) credentials become new empty vault slots named "&lt;node&gt; credential"
    /// ("&lt;node&gt; gateway credential" for gateway credentials). Sets MasterDocumentId = source DocumentId and gives
    /// the export a new DocumentId.
    /// </summary>
    public static ConnectionDocument CreateShareable(ConnectionDocument source, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        var export = Cloner.Clone(source);
        export.DocumentId = Guid.NewGuid();
        export.MasterDocumentId = source.MasterDocumentId ?? source.DocumentId;
        export.Settings = new DocumentSettings();

        if (options.FolderIds is { } folderIds)
            FilterFolders(export.Root, folderIds, includeAll: folderIds.Contains(export.Root.Id));

        foreach (var slot in export.Vault)
            StripSlot(slot, options.IncludeUsernames);

        foreach (var folder in AllFolders(export.Root))
        {
            ProcessNode(export, folder.Id, folder.Name, folder.Credentials, folder.Gateway, options);
            if (!options.IncludeNotes)
                folder.Notes = null;
            foreach (var host in folder.Hosts)
            {
                ProcessNode(export, host.Id, host.Name, host.Credentials, host.Gateway, options);
                if (!options.IncludeNotes)
                    host.Notes = null;
            }
        }

        if (options.FolderIds is not null)
        {
            // Only keep slots that the exported part still uses.
            var used = AllRefs(export.Root).Where(r => r.Mode == CredentialMode.Vault && r.VaultId is not null)
                .Select(r => r.VaultId!.Value).ToHashSet();
            export.Vault.RemoveAll(c => !used.Contains(c.Id));
        }

        export.MasterNodeIds = AllNodeIds(export.Root).ToList();
        return export;
    }

    /// <summary>
    /// Brings folders/hosts from <paramref name="master"/> into <paramref name="local"/>: adds new nodes, updates changed
    /// ones (match by Id), removes nodes deleted in master. Nodes the user added locally (not known from a previous
    /// master, see <see cref="ConnectionDocument.MasterNodeIds"/>) are kept under their old parent, or the root if that
    /// parent is gone. Local vault secrets are kept (slot matched by Id, name updated); new slots are added empty;
    /// local-only slots are kept.
    /// </summary>
    public static MergeResult UpdateFromMaster(ConnectionDocument local, ConnectionDocument master)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(master);

        var masterId = master.MasterDocumentId ?? master.DocumentId;
        if (local.MasterDocumentId is { } existing && existing != masterId)
            throw new InvalidOperationException("This master file belongs to a different master document.");

        // TODO(DevPiet): several full tree walks + JSON compares; fine for hundreds of hosts, revisit for thousands.
        var previousMasterIds = local.MasterNodeIds.ToHashSet();
        var localNodes = IndexNodes(local.Root);
        var newRoot = Cloner.Clone(master.Root);
        var masterNodes = IndexNodes(newRoot);

        int added = 0, updated = 0, removed = 0;
        foreach (var (id, node) in masterNodes)
        {
            if (id == newRoot.Id)
                continue;
            if (!localNodes.TryGetValue(id, out var old))
                added++;
            else if (!SameOwnContent(old.Node, node.Node))
                updated++;
        }

        // Local nodes not in master: either deleted in master, or added locally.
        var localOnly = new List<(object Node, Guid ParentId)>();
        foreach (var (id, node) in localNodes)
        {
            if (id == local.Root.Id || masterNodes.ContainsKey(id))
                continue;
            if (previousMasterIds.Contains(id))
            {
                removed++;
                continue;
            }
            // A local-only child of a local-only folder travels along with that folder.
            if (IsLocalOnly(node.ParentId))
                continue;
            localOnly.Add((node.Node, node.ParentId));
        }

        foreach (var (node, parentId) in localOnly)
        {
            var target = masterNodes.TryGetValue(parentId, out var p) && p.Node is Folder f ? f : newRoot;
            switch (node)
            {
                case Folder folder: target.Folders.Add(folder); break;
                case HostEntry host: target.Hosts.Add(host); break;
            }
        }

        local.Root = newRoot;

        int newSlots = 0;
        foreach (var masterSlot in master.Vault)
        {
            var localSlot = local.FindVaultCredential(masterSlot.Id);
            if (localSlot is null)
            {
                var slot = Cloner.Clone(masterSlot);
                StripSlot(slot, keepUsername: true);
                local.Vault.Add(slot);
                newSlots++;
            }
            else
            {
                localSlot.Name = masterSlot.Name;
                localSlot.Username ??= masterSlot.Username;
                localSlot.Domain ??= masterSlot.Domain;
            }
        }

        local.MasterDocumentId = masterId;
        local.MasterNodeIds = masterNodes.Keys.Where(id => id != newRoot.Id).ToList();
        return new MergeResult(added, updated, removed, newSlots);

        bool IsLocalOnly(Guid id) => id != local.Root.Id && !masterNodes.ContainsKey(id) && !previousMasterIds.Contains(id);
    }

    private static void StripSlot(Credential slot, bool keepUsername)
    {
        slot.Password = null;
        slot.PrivateKeyPem = null;
        slot.Passphrase = null;
        if (!keepUsername)
        {
            slot.Username = null;
            slot.Domain = null;
        }
    }

    private static void ProcessNode(ConnectionDocument export, Guid nodeId, string nodeName, CredentialRef credentials, GatewaySettings gateway, ExportOptions options)
    {
        InlineToSlot(export, credentials, SlotId(nodeId, "credential"), $"{nodeName} credential", options.IncludeUsernames);
        if (options.IncludeGateways)
            InlineToSlot(export, gateway.Credentials, SlotId(nodeId, "gateway"), $"{nodeName} gateway credential", options.IncludeUsernames);
        else
            ResetGateway(gateway);
    }

    private static void ResetGateway(GatewaySettings gateway)
    {
        var fresh = new GatewaySettings();
        gateway.Mode = fresh.Mode;
        gateway.Host = fresh.Host;
        gateway.Port = fresh.Port;
        gateway.Credentials = fresh.Credentials;
        gateway.UseConnectionCredentials = fresh.UseConnectionCredentials;
        gateway.BypassForLocal = fresh.BypassForLocal;
    }

    /// <summary>
    /// Deterministic slot id for an inline credential, so every export of the same node gives the same slot and
    /// UpdateFromMaster keeps the colleague's filled-in secret instead of adding a new empty slot each time.
    /// </summary>
    private static Guid SlotId(Guid nodeId, string purpose)
    {
        Span<byte> input = stackalloc byte[16 + purpose.Length];
        nodeId.TryWriteBytes(input);
        System.Text.Encoding.ASCII.GetBytes(purpose, input[16..]);
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private static void InlineToSlot(ConnectionDocument export, CredentialRef reference, Guid slotId, string name, bool keepUsername)
    {
        if (reference.Mode == CredentialMode.Custom)
        {
            var slot = new Credential { Id = slotId, Name = name };
            if (keepUsername && reference.Inline is { } inline)
            {
                slot.Username = inline.Username;
                slot.Domain = inline.Domain;
            }
            export.Vault.Add(slot);
            reference.Mode = CredentialMode.Vault;
            reference.VaultId = slot.Id;
        }
        reference.Inline = null;   // also drops stale inline data on non-Custom refs
    }

    /// <summary>Keeps only the selected folders (with subtree) and the folders on the way to them.</summary>
    private static void FilterFolders(Folder folder, ISet<Guid> folderIds, bool includeAll)
    {
        if (includeAll)
            return;
        folder.Hosts.Clear();
        folder.Folders.RemoveAll(child => !folderIds.Contains(child.Id) && !ContainsAny(child, folderIds));
        foreach (var child in folder.Folders)
            FilterFolders(child, folderIds, folderIds.Contains(child.Id));
    }

    private static bool ContainsAny(Folder folder, ISet<Guid> ids) =>
        folder.Folders.Any(f => ids.Contains(f.Id) || ContainsAny(f, ids));

    private static IEnumerable<Folder> AllFolders(Folder root)
    {
        yield return root;
        foreach (var child in root.Folders)
            foreach (var f in AllFolders(child))
                yield return f;
    }

    private static IEnumerable<CredentialRef> AllRefs(Folder root) =>
        AllFolders(root).SelectMany(f =>
            new[] { f.Credentials, f.Gateway.Credentials }
                .Concat(f.Hosts.SelectMany(h => new[] { h.Credentials, h.Gateway.Credentials })));

    private static IEnumerable<Guid> AllNodeIds(Folder root) =>
        AllFolders(root).Where(f => f != root).Select(f => f.Id)
            .Concat(AllFolders(root).SelectMany(f => f.Hosts).Select(h => h.Id));

    private static Dictionary<Guid, (object Node, Guid ParentId)> IndexNodes(Folder root)
    {
        var index = new Dictionary<Guid, (object, Guid)> { [root.Id] = (root, Guid.Empty) };
        foreach (var folder in AllFolders(root))
        {
            foreach (var child in folder.Folders)
                index[child.Id] = (child, folder.Id);
            foreach (var host in folder.Hosts)
                index[host.Id] = (host, folder.Id);
        }
        return index;
    }

    /// <summary>Compares a node's own settings (children of folders are ignored).</summary>
    private static bool SameOwnContent(object a, object b)
    {
        if (a.GetType() != b.GetType())
            return false;
        return a switch
        {
            HostEntry ha => Json(ha).SequenceEqual(Json((HostEntry)b)),
            Folder fa => Json(Shallow(fa)).SequenceEqual(Json(Shallow((Folder)b))),
            _ => false,
        };

        static byte[] Json(object node) => node switch
        {
            HostEntry h => JsonSerializer.SerializeToUtf8Bytes(h, ConduitJsonContext.Default.HostEntry),
            Folder f => JsonSerializer.SerializeToUtf8Bytes(f, ConduitJsonContext.Default.Folder),
            _ => [],
        };

        static Folder Shallow(Folder f) => new()
        {
            Id = f.Id, Name = f.Name, Credentials = f.Credentials, Gateway = f.Gateway, Notes = f.Notes,
        };
    }
}
