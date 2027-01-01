using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Serialization;
using Conduit.Core.Storage;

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
    /// <summary>Limits for a master file, far above real use, so a crafted one cannot freeze the app.</summary>
    internal const int MaxNodes = 50_000;
    internal const int MaxVault = 5_000;
    internal const int MaxGroups = 5_000;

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
        export.Server = null;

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

        var exportedHosts = export.EnumerateHosts().Select(x => x.Host.Id).ToHashSet();
        foreach (var group in export.Groups)
            group.HostIds.RemoveAll(id => !exportedHosts.Contains(id));

        if (options.FolderIds is not null)
        {
            // The name of a group can say something about hosts that are not shared.
            export.Groups.RemoveAll(g => g.HostIds.Count == 0);

            // Only keep slots that the exported part still uses.
            var used = AllRefs(export.Root).Where(r => r.Mode == CredentialMode.Vault && r.VaultId is not null)
                .Select(r => r.VaultId!.Value).ToHashSet();
            export.Vault.RemoveAll(c => !used.Contains(c.Id));

            // Host keys carry host names too: only keep those of exported SSH and VNC hosts.
            export.KnownHosts.RemoveAll(k => !export.EnumerateHosts().Any(x =>
                x.Host.Protocol is Protocol.Ssh or Protocol.Vnc
                && k.IsFor(x.Host.Address, x.Host.Port ?? ConnectionResolver.DefaultPort(x.Host.Protocol))));
        }

        export.MasterNodeIds = AllNodeIds(export.Root).ToList();
        export.MasterGroupIds = export.Groups.Select(g => g.Id).ToList();
        return export;
    }

    /// <summary>
    /// What <see cref="UpdateFromMaster"/> would do, without touching <paramref name="local"/>. Show this before
    /// updating: a master file decides where your stored credentials are sent. Throws like UpdateFromMaster.
    /// </summary>
    public static UpdatePreview PreviewUpdate(ConnectionDocument local, ConnectionDocument master)
    {
        ArgumentNullException.ThrowIfNull(local);
        var before = Cloner.Clone(local);
        var after = Cloner.Clone(local);
        var totals = UpdateFromMaster(after, master);
        return UpdatePreviewBuilder.Build(before, after, totals);
    }

    /// <summary>
    /// Brings folders/hosts from <paramref name="master"/> into <paramref name="local"/>: adds new nodes, updates changed
    /// ones (match by Id), removes nodes deleted in master. Nodes the user added locally (not known from a previous
    /// master, see <see cref="ConnectionDocument.MasterNodeIds"/>) are kept under their old parent, or the root if that
    /// parent is gone. Local vault secrets are kept (slot matched by Id, name updated); new slots are added empty;
    /// local-only slots are kept. Groups follow the same rules, see <see cref="MergeGroups"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file belongs to another master.</exception>
    /// <exception cref="CorruptFileException">The master file is damaged or crafted.</exception>
    public static MergeResult UpdateFromMaster(ConnectionDocument local, ConnectionDocument master)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(master);

        var masterId = master.MasterDocumentId ?? master.DocumentId;
        if (local.MasterDocumentId is { } existing && existing != masterId)
            throw new InvalidOperationException("This master file belongs to a different master document.");

        EnsureValid(master);

        var previousMasterIds = local.MasterNodeIds.ToHashSet();
        var localNodes = IndexNodes(local.Root);
        var newRoot = Cloner.Clone(master.Root);
        var masterNodes = IndexNodes(newRoot);

        EnsureSameKinds(local.Root, localNodes, newRoot, masterNodes);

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
            // What came from the master is placed (or removed) by the master. Without this a host inside a moved
            // folder would exist twice: at its old address, and at whatever address the master gives it.
            if (node is Folder own)
                Prune(own, id => masterNodes.ContainsKey(id) || previousMasterIds.Contains(id));
            var target = masterNodes.TryGetValue(parentId, out var p) && p.Node is Folder f ? f : newRoot;
            switch (node)
            {
                case Folder folder: target.Folders.Add(folder); break;
                case HostEntry host: target.Hosts.Add(host); break;
            }
        }

        local.Root = newRoot;
        MergeGroups(local, master, masterNodes.Keys);

        int newSlots = 0;
        var localVault = new Dictionary<Guid, Credential>(local.Vault.Count);
        foreach (var c in local.Vault)
            localVault.TryAdd(c.Id, c);   // first wins, like FindVaultCredential
        foreach (var masterSlot in master.Vault)
        {
            if (!localVault.TryGetValue(masterSlot.Id, out var localSlot))
            {
                var slot = Cloner.Clone(masterSlot);
                StripSlot(slot, keepUsername: true);
                local.Vault.Add(slot);
                localVault.TryAdd(slot.Id, slot);
                newSlots++;
            }
            else
            {
                localSlot.Name = masterSlot.Name;
                // A filled credential is the user's: adding a domain would send its next sign-in somewhere else.
                if (localSlot.HasSecret) continue;
                localSlot.Kind ??= masterSlot.Kind;
                localSlot.Username ??= masterSlot.Username;
                localSlot.Domain ??= masterSlot.Domain;
            }
        }

        local.MasterDocumentId = masterId;
        local.MasterNodeIds = masterNodes.Keys.Where(id => id != newRoot.Id).ToList();
        return new MergeResult(added, updated, removed, newSlots);

        bool IsLocalOnly(Guid id) => id != local.Root.Id && !masterNodes.ContainsKey(id) && !previousMasterIds.Contains(id);
    }

    /// <summary>
    /// The master decides on its own groups and which of its hosts are in them. Kept: groups the user made, and the
    /// user's own hosts in a master group. Call after the folder tree was merged.
    /// </summary>
    private static void MergeGroups(ConnectionDocument local, ConnectionDocument master, IReadOnlyCollection<Guid> masterNodeIds)
    {
        var known = local.EnumerateHosts().Select(x => x.Host.Id).ToHashSet();
        var ownHosts = known.Except(masterNodeIds).ToHashSet();
        var previousMasterIds = local.MasterGroupIds.ToHashSet();
        var localGroups = new Dictionary<Guid, ConnectionGroup>();
        foreach (var group in local.Groups)
            localGroups.TryAdd(group.Id, group);

        var merged = new List<ConnectionGroup>();
        foreach (var masterGroup in master.Groups)
        {
            var group = Cloner.Clone(masterGroup);
            if (localGroups.Remove(group.Id, out var old))
                group.HostIds.AddRange(old.HostIds.Where(ownHosts.Contains));
            merged.Add(group);
        }
        var own = local.Groups.Where(g => localGroups.ContainsKey(g.Id) && !previousMasterIds.Contains(g.Id)).ToList();
        foreach (var group in local.Server is null ? merged.Concat(own) : merged)   // on a server, a host comes back with the access to it
            group.HostIds = group.HostIds.Where(known.Contains).Distinct().ToList();
        merged.AddRange(own);

        local.Groups = merged;
        local.MasterGroupIds = master.Groups.Select(g => g.Id).ToList();
    }

    /// <summary>Removes all matching nodes below the folder. Local-only nodes inside them have their own place in the merge.</summary>
    private static void Prune(Folder folder, Func<Guid, bool> remove)
    {
        folder.Hosts.RemoveAll(h => remove(h.Id));
        folder.Folders.RemoveAll(f => remove(f.Id));
        foreach (var child in folder.Folders)
            Prune(child, remove);
    }

    /// <summary>An id means the same thing in both files: a host stays a host, the root stays the root.</summary>
    private static void EnsureSameKinds(Folder localRoot, Dictionary<Guid, (object Node, Guid ParentId)> localNodes,
        Folder masterRoot, Dictionary<Guid, (object Node, Guid ParentId)> masterNodes)
    {
        foreach (var (id, node) in masterNodes)
        {
            if (localNodes.TryGetValue(id, out var old)
                && (old.Node.GetType() != node.Node.GetType() || (id == localRoot.Id) != (id == masterRoot.Id)))
                throw new CorruptFileException("The master file reuses an id for something else.");
        }
    }

    /// <summary>
    /// A master file is untrusted input. Duplicate ids would let the preview show one host and the connection use
    /// another; missing nodes and undefined enum values would fail later on, at connect time.
    /// </summary>
    private static void EnsureValid(ConnectionDocument master)
    {
        if (master.Root is null || master.Vault is null || master.Vault.Any(c => c is null))
            throw new CorruptFileException("The master file is incomplete.");
        if (master.Vault.Count > MaxVault)
            throw new CorruptFileException("The master file is too large.");
        if (master.Groups is null || master.Groups.Any(g => g?.HostIds is null))
            throw new CorruptFileException("The master file is incomplete.");
        if (master.Groups.Count > MaxGroups || master.Groups.Sum(g => (long)g.HostIds.Count) > MaxNodes)
            throw new CorruptFileException("The master file is too large.");
        if (master.Groups.DistinctBy(g => g.Id).Count() != master.Groups.Count)
            throw new CorruptFileException("The master file contains the same id twice.");
        var ids = new HashSet<Guid>();
        Check(master.Root);

        void Check(Folder folder)
        {
            CheckNode(folder.Id, folder.Credentials, folder.Gateway);
            CheckAddress(folder.Gateway?.Host, folder.Name);
            foreach (var host in folder.Hosts ?? [])
            {
                if (host is null || !Enum.IsDefined(host.Protocol))
                    throw new CorruptFileException("The master file contains an invalid host.");
                CheckNode(host.Id, host.Credentials, host.Gateway);
                CheckAddress(host.Address, host.Name);
                CheckAddress(host.Gateway?.Host, host.Name);
            }
            foreach (var child in folder.Folders ?? [])
                Check(child ?? throw new CorruptFileException("The master file contains an invalid folder."));
        }

        static void CheckAddress(string? address, string? name)
        {
            if (!HostAddress.IsReadable(address))
                throw new CorruptFileException($"The address or gateway of \"{name}\" can be read as another one (spaces, invisible characters or an unusual IP notation).");
        }

        void CheckNode(Guid id, CredentialRef? credentials, GatewaySettings? gateway)
        {
            if (ids.Count >= MaxNodes)
                throw new CorruptFileException("The master file is too large.");
            if (!ids.Add(id))
                throw new CorruptFileException("The master file contains the same id twice.");
            if (!Enum.IsDefined(credentials?.Mode ?? default) || !Enum.IsDefined(gateway?.Mode ?? default)
                || !Enum.IsDefined(gateway?.Credentials?.Mode ?? default))
                throw new CorruptFileException("The master file contains an invalid setting.");
        }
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
        InlineToSlot(export, credentials, nodeId, nodeName, gateway: false, options.IncludeUsernames);
        if (options.IncludeGateways)
            InlineToSlot(export, gateway.Credentials, nodeId, nodeName, gateway: true, options.IncludeUsernames);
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

    /// <summary>Slot id (a SHA-256) and name are only built for Custom refs: most nodes inherit.</summary>
    private static void InlineToSlot(ConnectionDocument export, CredentialRef reference, Guid nodeId, string nodeName, bool gateway, bool keepUsername)
    {
        if (reference.Mode == CredentialMode.Custom)
        {
            var slot = gateway
                ? new Credential { Id = SlotId(nodeId, "gateway"), Name = $"{nodeName} gateway credential" }
                : new Credential { Id = SlotId(nodeId, "credential"), Name = $"{nodeName} credential" };
            slot.Kind = reference.Inline?.Kind;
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

    private static IEnumerable<Folder> AllFolders(Folder root) => DocumentQueries.PreOrder(root, includeRoot: true);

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
    private static bool SameOwnContent(object a, object b) => (a, b) switch
    {
        (HostEntry ha, HostEntry hb) => ModelComparer.SameOwnContent(ha, hb),
        (Folder fa, Folder fb) => ModelComparer.SameOwnContent(fa, fb),
        _ => false,
    };
}
