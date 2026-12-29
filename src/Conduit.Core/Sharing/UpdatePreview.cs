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

public enum ChangedField { Name, Folder, Destination, Protocol, Credential, Gateway, GatewayCredential, LocalDrives, Other }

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
/// <param name="NeedsReview">Stored credentials would go somewhere new, or local drives become available to the server.</param>
public sealed record NodeChange(
    Guid Id, bool IsFolder, string Name, IReadOnlyList<string> Path, NodeChangeKind Kind,
    IReadOnlyList<FieldChange> Fields, IReadOnlyList<string> StoredCredentials, bool NeedsReview);

/// <param name="Totals">What <see cref="MasterExport.UpdateFromMaster"/> will report.</param>
/// <param name="Changes">Changes that need a review first, then in tree order.</param>
public sealed record UpdatePreview(MergeResult Totals, IReadOnlyList<NodeChange> Changes)
{
    public int ReviewCount => Changes.Count(c => c.NeedsReview);
}

/// <summary>
/// Compares the document before and after an update from a master file. Hosts are compared by how they really connect
/// (inherited credentials and gateway resolved), so a changed folder shows up on every host it affects.
/// </summary>
internal static class UpdatePreviewBuilder
{
    public static UpdatePreview Build(ConnectionDocument before, ConnectionDocument after, MergeResult totals)
    {
        var changes = new List<NodeChange>();
        var oldFolders = IndexFolders(before);
        var newFolders = IndexFolders(after);
        var oldHosts = new Dictionary<Guid, HostEntry>();
        foreach (var (host, _) in before.EnumerateHosts())
            oldHosts.TryAdd(host.Id, host);
        var newHostIds = after.EnumerateHosts().Select(x => x.Host.Id).ToHashSet();

        foreach (var (id, (folder, path)) in newFolders)
        {
            // The root is the same folder even when the ids differ (first import into an own file).
            var old = id == after.Root.Id ? (before.Root, (IReadOnlyList<string>)[]) : oldFolders.GetValueOrDefault(id);
            AddFolder(old.Item1, old.Item2, folder, path);
            foreach (var host in folder.Hosts)
                AddHost(oldHosts.GetValueOrDefault(host.Id), host);
        }
        foreach (var (id, (folder, path)) in oldFolders)
        {
            if (id != before.Root.Id && !newFolders.ContainsKey(id))
                changes.Add(new NodeChange(id, true, folder.Name, path, NodeChangeKind.Removed, [], [], false));
            foreach (var host in folder.Hosts.Where(h => !newHostIds.Contains(h.Id)))
                changes.Add(new NodeChange(host.Id, false, host.Name, PathOf(before, host.Id), NodeChangeKind.Removed, [], [], false));
        }

        return new UpdatePreview(totals, [.. changes.OrderBy(c => c.NeedsReview ? 0 : 1)]);   // stable sort

        void AddFolder(Folder? old, IReadOnlyList<string>? oldPath, Folder folder, IReadOnlyList<string> path)
        {
            if (old is null)
            {
                changes.Add(new NodeChange(folder.Id, true, folder.Name, path, NodeChangeKind.Added, [], [], false));
                return;
            }
            var fields = new List<FieldChange>();
            Compare(fields, ChangedField.Name, ChangeValue.Of(old.Name), ChangeValue.Of(folder.Name));
            ComparePath(fields, oldPath!, path);
            Compare(fields, ChangedField.Credential, Describe(before, old.Credentials), Describe(after, folder.Credentials),
                same: SameRef(old.Credentials, folder.Credentials));
            Compare(fields, ChangedField.Gateway, Describe(old.Gateway), Describe(folder.Gateway));
            if (fields.Count == 0 && !SameExceptId(old, folder))
                fields.Add(new FieldChange(ChangedField.Other, null, null));
            if (fields.Count > 0)
                changes.Add(new NodeChange(folder.Id, true, folder.Name, path, NodeChangeKind.Updated, fields, [], false));
        }

        void AddHost(HostEntry? old, HostEntry host)
        {
            var now = ConnectionResolver.Resolve(after, host.Id);
            var was = old is null ? null : ConnectionResolver.Resolve(before, host.Id);
            var path = PathOf(after, host.Id);
            var fields = new List<FieldChange>();

            if (old is not null)
            {
                Compare(fields, ChangedField.Name, ChangeValue.Of(old.Name), ChangeValue.Of(host.Name));
                ComparePath(fields, PathOf(before, host.Id), path);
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

            var drives = host.Protocol == Protocol.Rdp && host.Rdp.RedirectDrives;
            var drivesBefore = old is { Protocol: Protocol.Rdp, Rdp.RedirectDrives: true };
            if (drives != drivesBefore)
                fields.Add(new FieldChange(ChangedField.LocalDrives, old is null ? null : OnOff(drivesBefore), OnOff(drives)));

            var ownChange = old is not null && !ModelComparer.SameOwnContent(old, host);
            if (ownChange && fields.Count == 0)
                fields.Add(new FieldChange(ChangedField.Other, null, null));
            if (old is not null && fields.Count == 0)
                return;

            var stored = routeChanged ? StoredCredentials(now) : [];
            // Drives that were already shared become reachable for another machine when the destination changes.
            var exposesDrives = drives && (!drivesBefore || routeChanged);
            var kind = old is null ? NodeChangeKind.Added : ownChange ? NodeChangeKind.Updated : NodeChangeKind.Affected;
            changes.Add(new NodeChange(host.Id, false, host.Name, path, kind, fields, stored, stored.Count > 0 || exposesDrives));
        }

        // The user knows a slot by the name in their own file; the master may rename it in the same update.
        string SlotName(Credential c) => before.FindVaultCredential(c.Id)?.Name ?? c.Name;

        List<string> StoredCredentials(ResolvedConnection c)
        {
            var names = new List<string>();
            if (c.Credentials.Credential is { HasSecret: true } own) names.Add(SlotName(own));
            if (c.Gateway is { Enabled: true, Credentials.Credential: { HasSecret: true } gw } && !names.Contains(SlotName(gw))) names.Add(SlotName(gw));
            return names;
        }

        ChangeValue DescribeResolved(ResolvedCredential r) => r.Credential is { } c
            ? after.FindVaultCredential(c.Id) is not null || before.FindVaultCredential(c.Id) is not null
                ? ChangeValue.Of(SlotName(c))
                : new ChangeValue(ChangeValueKind.OnNode)
            : new ChangeValue(r.Kind switch
            {
                CredentialMode.Ask => ChangeValueKind.Ask,
                CredentialMode.Vault => ChangeValueKind.MissingSlot,
                CredentialMode.Custom => ChangeValueKind.OnNode,
                _ => ChangeValueKind.NotSet,
            });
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

    private static ChangeValue Destination(ResolvedConnection c) => ChangeValue.Of($"{c.Address}:{c.Port}");

    private static ChangeValue ProtocolOf(ResolvedConnection c) => ChangeValue.Of(c.Host.Protocol.ToString().ToUpperInvariant());

    private static ChangeValue Route(ResolvedGateway g) => g.Enabled ? ChangeValue.Of($"{g.Host}:{g.Port}") : new ChangeValue(ChangeValueKind.Off);

    private static ChangeValue OnOff(bool on) => new(on ? ChangeValueKind.On : ChangeValueKind.Off);

    private static ChangeValue Describe(GatewaySettings g) => g.Mode switch
    {
        GatewayMode.On => ChangeValue.Of($"{g.Host}:{g.Port}"),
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

    private static List<string> PathOf(ConnectionDocument doc, Guid id) =>
        ConnectionResolver.PathTo(doc, id).Skip(1).Select(f => f.Name).ToList();

    /// <summary>All folders incl. the root, in tree order, with the names of the folders above them.</summary>
    private static Dictionary<Guid, (Folder Folder, IReadOnlyList<string> Path)> IndexFolders(ConnectionDocument doc)
    {
        var index = new Dictionary<Guid, (Folder, IReadOnlyList<string>)> { [doc.Root.Id] = (doc.Root, []) };
        foreach (var child in doc.Root.Folders) Add(child, []);
        return index;

        void Add(Folder folder, IReadOnlyList<string> path)
        {
            index[folder.Id] = (folder, path);
            foreach (var child in folder.Folders) Add(child, [.. path, folder.Name]);
        }
    }
}
