using Conduit.Core.Model;

namespace Conduit.Core.Serialization;

/// <summary>
/// Hand-written deep copies of the model. Same result as a JSON roundtrip (null sub-objects and collections become
/// their defaults, like the deserializer does), but without the serializer: ~10x faster and no extra copies of
/// secrets (strings are immutable and shared, not re-created).
/// <para>Keep in sync with the model: <c>ClonerTests</c> fills every public property through reflection and fails
/// when a property is not copied.</para>
/// </summary>
internal static class Cloner
{
    public static ConnectionDocument Clone(ConnectionDocument doc) => new()
    {
        SchemaVersion = doc.SchemaVersion,
        DocumentId = doc.DocumentId,
        MasterDocumentId = doc.MasterDocumentId,
        MasterNodeIds = doc.MasterNodeIds is { } ids ? [.. ids] : [],
        Server = doc.Server is { } server ? Clone(server) : null,
        Root = doc.Root is { } root ? Clone(root) : new Folder(),
        Vault = CloneList(doc.Vault, Clone),
        Groups = CloneList(doc.Groups, Clone),
        MasterGroupIds = doc.MasterGroupIds is { } groupIds ? [.. groupIds] : [],
        Settings = doc.Settings is { } s ? Clone(s) : new DocumentSettings(),
        KnownHosts = CloneList(doc.KnownHosts, Clone),
    };

    public static Folder Clone(Folder folder) => new()
    {
        Id = folder.Id,
        Name = folder.Name ?? "",
        Folders = CloneList(folder.Folders, Clone),
        Hosts = CloneList(folder.Hosts, Clone),
        Credentials = Clone(folder.Credentials),
        Gateway = Clone(folder.Gateway),
        Notes = folder.Notes,
    };

    public static HostEntry Clone(HostEntry host) => new()
    {
        Id = host.Id,
        Name = host.Name ?? "",
        Address = host.Address ?? "",
        Port = host.Port,
        Protocol = host.Protocol,
        Credentials = Clone(host.Credentials),
        Gateway = Clone(host.Gateway),
        Rdp = host.Rdp is { } rdp ? Clone(rdp) : new RdpOptions(),
        Ssh = host.Ssh is { } ssh ? Clone(ssh) : new SshOptions(),
        Vnc = host.Vnc is { } vnc ? Clone(vnc) : new VncOptions(),
        Notes = host.Notes,
    };

    public static ConnectionGroup Clone(ConnectionGroup group) => new()
    {
        Id = group.Id,
        Name = group.Name ?? "",
        HostIds = group.HostIds is { } ids ? [.. ids] : [],
    };

    public static Credential Clone(Credential credential) => new()
    {
        Id = credential.Id,
        Name = credential.Name ?? "",
        Kind = credential.Kind,
        Username = credential.Username,
        Domain = credential.Domain,
        Password = credential.Password,
        PrivateKeyPem = credential.PrivateKeyPem,
        Passphrase = credential.Passphrase,
    };

    private static CredentialRef Clone(CredentialRef? reference) => reference is null
        ? new CredentialRef()
        : new CredentialRef
        {
            Mode = reference.Mode,
            VaultId = reference.VaultId,
            Inline = reference.Inline is { } inline ? Clone(inline) : null,
        };

    private static GatewaySettings Clone(GatewaySettings? gateway) => gateway is null
        ? new GatewaySettings()
        : new GatewaySettings
        {
            Mode = gateway.Mode,
            Host = gateway.Host,
            Port = gateway.Port,
            Credentials = Clone(gateway.Credentials),
            UseConnectionCredentials = gateway.UseConnectionCredentials,
            BypassForLocal = gateway.BypassForLocal,
        };

    private static RdpOptions Clone(RdpOptions o) => new()
    {
        Width = o.Width,
        Height = o.Height,
        FullScreen = o.FullScreen,
        RedirectClipboard = o.RedirectClipboard,
        RedirectDrives = o.RedirectDrives,
        RedirectPrinters = o.RedirectPrinters,
        AdminSession = o.AdminSession,
    };

    private static SshOptions Clone(SshOptions o) => new()
    {
        TerminalFont = o.TerminalFont,
        FontSize = o.FontSize,
        AgentForwarding = o.AgentForwarding,
    };

    private static VncOptions Clone(VncOptions o) => new()
    {
        ViewOnly = o.ViewOnly,
        ScaleToFit = o.ScaleToFit,
        ShareClipboard = o.ShareClipboard,
    };

    private static DocumentSettings Clone(DocumentSettings s) => new()
    {
        OpenHostIds = s.OpenHostIds is { } ids ? [.. ids] : [],
        SelectedNodeId = s.SelectedNodeId,
    };

    private static ServerLink Clone(ServerLink s) => new()
    {
        Url = s.Url ?? "",
        Name = s.Name ?? "",
        TenantId = s.TenantId ?? "",
        ClientId = s.ClientId ?? "",
        Scope = s.Scope ?? "",
        Account = s.Account,
        ETag = s.ETag,
        LastRefreshUtc = s.LastRefreshUtc,
        CheckedAccounts = s.CheckedAccounts is { } accounts ? [.. accounts] : [],
    };

    private static KnownHost Clone(KnownHost k) => new()
    {
        Host = k.Host ?? "",
        Port = k.Port,
        KeyType = k.KeyType ?? "",
        Fingerprint = k.Fingerprint ?? "",
        AddedUtc = k.AddedUtc,
        FromServer = k.FromServer,
    };

    /// <summary>Null list -> empty (JSON omits it, the deserializer keeps the default). Null items stay null.</summary>
    private static List<T> CloneList<T>(List<T>? source, Func<T, T> clone) where T : class
    {
        if (source is null)
            return [];
        var list = new List<T>(source.Count);
        foreach (var item in source)
            list.Add(item is null ? null! : clone(item));
        return list;
    }
}
