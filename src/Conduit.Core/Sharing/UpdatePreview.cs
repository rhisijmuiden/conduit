using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Serialization;

namespace Conduit.Core.Sharing;

public enum NodeChangeKind
{
    Added,
    Updated,
    Removed,

    /// <summary>The host itself is the same, but a folder above it changes how it connects.</summary>
    Affected,
}

public enum ChangedField { Name, Folder, Destination, Protocol, Credential, Gateway, GatewayCredential, GatewayBypass, LocalDrives, Clipboard, Other }

public enum ChangeValueKind
{
    /// <summary><see cref="ChangeValue.Text"/> is shown as is (it comes from the file, so it is untrusted).</summary>
    Text,
    NotSet,
    Inherit,
    Ask,

    /// <summary>A credential stored on the node itself.</summary>
    OnNode,
    MissingSlot,
    Off,
    On,
}

public readonly record struct ChangeValue(ChangeValueKind Kind, string? Text = null)
{
    public static ChangeValue Of(string text) => new(ChangeValueKind.Text, text);
}

/// <summary>One changed setting. Before is null for an added node, After is null for a removed one.</summary>
public sealed record FieldChange(ChangedField Field, ChangeValue? Before, ChangeValue? After);

/// <param name="Path">Names of the folders above the node, from the top down.</param>
/// <param name="StoredCredentials">Names of the filled-in credentials that would be used at a new or changed destination.</param>
/// <param name="NeedsReview">
/// Credentials would go somewhere new, stored ones or the ones the user types for a host they already know, or local
/// drives become available to the server.
/// </param>
public sealed record NodeChange(
    Guid Id, bool IsFolder, string Name, IReadOnlyList<string> Path, NodeChangeKind Kind,
    IReadOnlyList<FieldChange> Fields, IReadOnlyList<string> StoredCredentials, bool NeedsReview)
{
    public bool ExposesDrives { get; init; }
}

/// <summary>A credential in the user's own vault that gets another name.</summary>
/// <param name="NeedsReview">
/// It is filled in. A harmless new name would make a later question about this credential look harmless too.
/// </param>
public sealed record CredentialRename(Guid Id, string Before, string After, bool NeedsReview);

/// <summary>A group that is added, removed, renamed or gets other connections. Never changes how a host connects.</summary>
/// <param name="Before">Names of the connections in it, null for an added group.</param>
/// <param name="After">Names of the connections in it, null for a removed group.</param>
public sealed record GroupChange(
    Guid Id, string Name, string? OldName, NodeChangeKind Kind, IReadOnlyList<string>? Before, IReadOnlyList<string>? After);

/// <param name="Totals">What <see cref="MasterExport.UpdateFromMaster"/> will report.</param>
/// <param name="Changes">Changes that need a review first, then in tree order.</param>
public sealed record UpdatePreview(MergeResult Totals, IReadOnlyList<NodeChange> Changes)
{
    public IReadOnlyList<CredentialRename> RenamedCredentials { get; init; } = [];

    public IReadOnlyList<GroupChange> Groups { get; init; } = [];

    public int ReviewCount => Changes.Count(c => c.NeedsReview) + RenamedCredentials.Count(c => c.NeedsReview);
}

/// <summary>
/// Compares the document before and after an update from a master file. Hosts are compared by how they really connect
/// (inherited credentials and gateway resolved), so a changed folder shows up on every host it affects.
/// </summary>
internal static class UpdatePreviewBuilder
{
    /// <summary>A node with the folders above it, from the root down (empty for the root itself).</summary>
    private readonly record struct Placed<T>(T Node, IReadOnlyList<Folder> Above)
    {
        public List<string> Path => Above.Skip(1).Select(f => f.Name).ToList();
    }

    public static UpdatePreview Build(ConnectionDocument before, ConnectionDocument after, MergeResult totals)
    {
        var changes = new List<NodeChange>();
        var (oldFolders, oldHosts) = Index(before);
        var (newFolders, newHosts) = Index(after);
        var oldSlots = new Dictionary<Guid, Credential>();
        foreach (var c in before.Vault) oldSlots.TryAdd(c.Id, c);
        var newSlots = new Dictionary<Guid, Credential>();
        foreach (var c in after.Vault) newSlots.TryAdd(c.Id, c);

        foreach (var (id, folder) in newFolders)
        {
            // The root is the same folder even when the ids differ (first import into an own file).
            var oldId = id == after.Root.Id ? before.Root.Id : id;
            AddFolder(oldFolders.TryGetValue(oldId, out var old) ? old : null, folder);
            foreach (var host in folder.Node.Hosts)
                AddHost(oldHosts.TryGetValue(host.Id, out var oldHost) ? oldHost : null, newHosts[host.Id]);
        }
        foreach (var (id, folder) in oldFolders)
        {
            if (id != before.Root.Id && !newFolders.ContainsKey(id))
                changes.Add(new NodeChange(id, true, folder.Node.Name, folder.Path, NodeChangeKind.Removed, [], [], false));
            foreach (var host in folder.Node.Hosts.Where(h => !newHosts.ContainsKey(h.Id)))
                changes.Add(new NodeChange(host.Id, false, host.Name, oldHosts[host.Id].Path, NodeChangeKind.Removed, [], [], false));
        }

        return new UpdatePreview(totals, [.. changes.OrderBy(c => c.NeedsReview ? 0 : 1)])   // stable sort
        {
            RenamedCredentials = oldSlots.Values
                .Where(c => newSlots.TryGetValue(c.Id, out var now) && now.Name != c.Name)
                .Select(c => new CredentialRename(c.Id, c.Name, newSlots[c.Id].Name, c.HasSecret)).ToList(),
            Groups = CompareGroups(before, after, oldHosts, newHosts),
        };

        void AddFolder(Placed<Folder>? previous, Placed<Folder> current)
        {
            var folder = current.Node;
            if (previous is not { Node: var old } was)
            {
                changes.Add(new NodeChange(folder.Id, true, folder.Name, current.Path, NodeChangeKind.Added, [], [], false));
                return;
            }
            var fields = new List<FieldChange>();
            Compare(fields, ChangedField.Name, ChangeValue.Of(old.Name), ChangeValue.Of(folder.Name));
            ComparePath(fields, was.Path, current.Path);
            Compare(fields, ChangedField.Credential, Describe(before, old.Credentials), Describe(after, folder.Credentials),
                same: SameRef(old.Credentials, folder.Credentials));
            Compare(fields, ChangedField.Gateway, Describe(old.Gateway), Describe(folder.Gateway));
            if (folder.Gateway.Mode == GatewayMode.On && old.Gateway.Mode == GatewayMode.On)
                Compare(fields, ChangedField.GatewayBypass, OnOff(old.Gateway.BypassForLocal), OnOff(folder.Gateway.BypassForLocal));
            if (fields.Count == 0 && !SameExceptId(old, folder))
                fields.Add(new FieldChange(ChangedField.Other, null, null));
            if (fields.Count > 0)
                changes.Add(new NodeChange(folder.Id, true, folder.Name, current.Path, NodeChangeKind.Updated, fields, [], false));
        }

        void AddHost(Placed<HostEntry>? previous, Placed<HostEntry> current)
        {
            var host = current.Node;
            var old = previous?.Node;
            var now = ConnectionResolver.Resolve(after, host, current.Above);
            var was = previous is { } p ? ConnectionResolver.Resolve(before, p.Node, p.Above) : null;
            var fields = new List<FieldChange>();

            if (previous is not null)
            {
                Compare(fields, ChangedField.Name, ChangeValue.Of(old!.Name), ChangeValue.Of(host.Name));
                ComparePath(fields, previous.Value.Path, current.Path);
            }
            // Everything from here on decides where a stored credential goes.
            var first = fields.Count;
            Compare(fields, ChangedField.Destination, was is null ? null : Destination(was), Destination(now));
            Compare(fields, ChangedField.Protocol, was is null ? null : ProtocolOf(was), ProtocolOf(now));
            Compare(fields, ChangedField.Credential, was is null ? null : DescribeResolved(was.Credentials), DescribeResolved(now.Credentials),
                same: was is not null && SameCredential(was.Credentials, now.Credentials));
            if (was is not null || now.Gateway.Enabled)
                Compare(fields, ChangedField.Gateway, was is null ? null : Route(was.Gateway), Route(now.Gateway));
            if (now.Gateway.Enabled && (was is null || was.Gateway.Enabled))
                Compare(fields, ChangedField.GatewayCredential, was is null ? null : DescribeResolved(was.Gateway.Credentials!), DescribeResolved(now.Gateway.Credentials!),
                    same: was is not null && SameCredential(was.Gateway.Credentials!, now.Gateway.Credentials!));
            var routeChanged = fields.Count > first;

            if (was is { Gateway.Enabled: true } && now.Gateway.Enabled)
                Compare(fields, ChangedField.GatewayBypass, OnOff(was.Gateway.BypassForLocal), OnOff(now.Gateway.BypassForLocal));
            var drives = host.Protocol == Protocol.Rdp && host.Rdp.RedirectDrives;
            var drivesBefore = old is { Protocol: Protocol.Rdp, Rdp.RedirectDrives: true };
            if (drives != drivesBefore)
                fields.Add(new FieldChange(ChangedField.LocalDrives, old is null ? null : OnOff(drivesBefore), OnOff(drives)));
            if (old is { Protocol: Protocol.Rdp } && host.Protocol == Protocol.Rdp)
                Compare(fields, ChangedField.Clipboard, OnOff(old.Rdp.RedirectClipboard), OnOff(host.Rdp.RedirectClipboard));
            if (old is { Protocol: Protocol.Vnc } && host.Protocol == Protocol.Vnc)
                Compare(fields, ChangedField.Clipboard, OnOff(old.Vnc.ShareClipboard), OnOff(host.Vnc.ShareClipboard));

            var ownChange = old is not null && !ModelComparer.SameOwnContent(old, host);
            if (ownChange && fields.Count == 0)
                fields.Add(new FieldChange(ChangedField.Other, null, null));
            if (old is not null && fields.Count == 0)
                return;

            var stored = routeChanged ? StoredCredentials(now) : [];
            // Drives that were already shared become reachable for another machine when the destination changes.
            var exposesDrives = drives && (!drivesBefore || routeChanged);
            var kind = old is null ? NodeChangeKind.Added : ownChange ? NodeChangeKind.Updated : NodeChangeKind.Affected;
            changes.Add(new NodeChange(host.Id, false, host.Name, current.Path, kind, fields, stored,
                stored.Count > 0 || exposesDrives || (old is not null && routeChanged)) { ExposesDrives = exposesDrives });
        }

        // The user knows a slot by the name in their own file; the master may rename it in the same update.
        string SlotName(Credential c) => oldSlots.GetValueOrDefault(c.Id)?.Name ?? c.Name;

        List<string> StoredCredentials(ResolvedConnection c)
        {
            var names = new List<string>();
            if (c.Credentials.Credential is { HasSecret: true } own) names.Add(Label(own));
            if (c.Gateway is { Enabled: true, Credentials.Credential: { HasSecret: true } gw } && !names.Contains(Label(gw))) names.Add(Label(gw));
            return names;
        }

        // With the user name: that is what the user recognizes, whatever the slot is called.
        string Label(Credential c) => c.Username is not { Length: > 0 } user ? SlotName(c)
            : c.Domain is { Length: > 0 } domain ? $"{SlotName(c)} ({domain}\\{user})" : $"{SlotName(c)} ({user})";

        ChangeValue DescribeResolved(ResolvedCredential r) => r.Kind switch
        {
            CredentialMode.Vault when r.Credential is { } c => ChangeValue.Of(SlotName(c)),
            CredentialMode.Vault => new ChangeValue(ChangeValueKind.MissingSlot),
            CredentialMode.Ask => new ChangeValue(ChangeValueKind.Ask),
            CredentialMode.Custom => new ChangeValue(ChangeValueKind.OnNode),
            _ => new ChangeValue(ChangeValueKind.NotSet),
        };
    }

    private static List<GroupChange> CompareGroups(ConnectionDocument before, ConnectionDocument after,
        Dictionary<Guid, Placed<HostEntry>> oldHosts, Dictionary<Guid, Placed<HostEntry>> newHosts)
    {
        var changes = new List<GroupChange>();
        var old = new Dictionary<Guid, ConnectionGroup>();
        foreach (var group in before.Groups) old.TryAdd(group.Id, group);
        foreach (var group in after.Groups)
        {
            var now = Names(group, newHosts);
            if (!old.Remove(group.Id, out var was))
                changes.Add(new GroupChange(group.Id, group.Name, null, NodeChangeKind.Added, null, now));
            else if (was.Name != group.Name || !Members(was, oldHosts).SequenceEqual(Members(group, newHosts)))
                changes.Add(new GroupChange(group.Id, group.Name, was.Name, NodeChangeKind.Updated, Names(was, oldHosts), now));
        }
        foreach (var group in before.Groups.Where(g => old.Remove(g.Id)))
            changes.Add(new GroupChange(group.Id, group.Name, null, NodeChangeKind.Removed, Names(group, oldHosts), null));
        return changes;

        static IEnumerable<Guid> Members(ConnectionGroup group, Dictionary<Guid, Placed<HostEntry>> hosts) =>
            group.HostIds.Where(hosts.ContainsKey).Distinct();

        static List<string> Names(ConnectionGroup group, Dictionary<Guid, Placed<HostEntry>> hosts) =>
            Members(group, hosts).Select(id => hosts[id].Node.Name).ToList();
    }

    private static void Compare(List<FieldChange> fields, ChangedField field, ChangeValue? before, ChangeValue after, bool? same = null)
    {
        if (!(same ?? before == after))
            fields.Add(new FieldChange(field, before, after));
    }

    private static void ComparePath(List<FieldChange> fields, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        if (!before.SequenceEqual(after))
            fields.Add(new FieldChange(ChangedField.Folder, ChangeValue.Of("/" + string.Join(" / ", before)), ChangeValue.Of("/" + string.Join(" / ", after))));
    }

    private static ChangeValue Destination(ResolvedConnection c) => ChangeValue.Of(HostAddress.Display(c.Address, c.Port));

    private static ChangeValue ProtocolOf(ResolvedConnection c) => ChangeValue.Of(c.Host.Protocol.ToString().ToUpperInvariant());

    private static ChangeValue Route(ResolvedGateway g) => g.Enabled ? ChangeValue.Of(HostAddress.Display(g.Host, g.Port)) : new ChangeValue(ChangeValueKind.Off);

    private static ChangeValue OnOff(bool on) => new(on ? ChangeValueKind.On : ChangeValueKind.Off);

    private static ChangeValue Describe(GatewaySettings g) => g.Mode switch
    {
        GatewayMode.On => ChangeValue.Of(HostAddress.Display(g.Host, g.Port)),
        GatewayMode.Off => new ChangeValue(ChangeValueKind.Off),
        _ => new ChangeValue(ChangeValueKind.Inherit),
    };

    private static ChangeValue Describe(ConnectionDocument doc, CredentialRef r) => r.Mode switch
    {
        CredentialMode.Vault when r.VaultId is { } id && doc.FindVaultCredential(id) is { } c => ChangeValue.Of(c.Name),
        CredentialMode.Vault => new ChangeValue(ChangeValueKind.MissingSlot),
        CredentialMode.Ask => new ChangeValue(ChangeValueKind.Ask),
        CredentialMode.Custom => new ChangeValue(ChangeValueKind.OnNode),
        _ => new ChangeValue(ChangeValueKind.Inherit),
    };

    private static bool SameRef(CredentialRef a, CredentialRef b) =>
        a.Mode == b.Mode
        && (a.Mode != CredentialMode.Vault || a.VaultId == b.VaultId)
        && (a.Mode != CredentialMode.Custom || a.Inline?.Id == b.Inline?.Id);

    private static bool SameCredential(ResolvedCredential a, ResolvedCredential b) =>
        a.Credential?.Id == b.Credential?.Id && a.Kind == b.Kind;

    private static bool SameExceptId(Folder a, Folder b)
    {
        if (a.Id == b.Id) return ModelComparer.SameOwnContent(a, b);
        var copy = new Folder { Id = b.Id, Name = a.Name, Credentials = a.Credentials, Gateway = a.Gateway, Notes = a.Notes };
        return ModelComparer.SameOwnContent(copy, b);
    }

    /// <summary>All folders (incl. the root) and hosts by id, in tree order, in one walk. The first of two equal ids wins.</summary>
    private static (Dictionary<Guid, Placed<Folder>> Folders, Dictionary<Guid, Placed<HostEntry>> Hosts) Index(ConnectionDocument doc)
    {
        var folders = new Dictionary<Guid, Placed<Folder>>();
        var hosts = new Dictionary<Guid, Placed<HostEntry>>();
        Add(doc.Root, []);
        return (folders, hosts);

        void Add(Folder folder, IReadOnlyList<Folder> above)
        {
            folders.TryAdd(folder.Id, new(folder, above));
            List<Folder> inside = [.. above, folder];
            foreach (var host in folder.Hosts) hosts.TryAdd(host.Id, new(host, inside));
            foreach (var child in folder.Folders) Add(child, inside);
        }
    }
}
