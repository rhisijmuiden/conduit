using System.Text.Json;
using System.Text.Json.Serialization;
using Conduit.Core.Model;
using Conduit.Core.Serialization;

namespace Conduit.Core.Remote;

/// <summary>What a server tells anyone who asks, so the client knows where to sign in.</summary>
/// <param name="Scope">Scope to request, always <see cref="ScopeFor"/> the client id.</param>
public sealed record ServerInfo(string Name, string Version, int ApiVersion, string TenantId, string ClientId, string Scope)
{
    public const int CurrentApiVersion = 1;

    /// <summary>
    /// The only scope a client asks a token for. Tied to the client id, so a rogue server cannot get a token for mail
    /// or for another internal service.
    /// </summary>
    public static string ScopeFor(string clientId) => $"api://{clientId}/access_as_user";
}

/// <summary>A named account slot. There is deliberately no field for a secret: colleagues fill in their own.</summary>
public sealed class RemoteAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public CredentialKind? Kind { get; set; }
    public string? Username { get; set; }
    public string? Domain { get; set; }
}

/// <summary>The folders, hosts and account names a server gives out. Never contains a secret.</summary>
public sealed class RemoteConnections
{
    public Guid DocumentId { get; set; }
    public Folder Root { get; set; } = new();
    public List<RemoteAccount> Accounts { get; set; } = [];
    public List<KnownHost> KnownHosts { get; set; } = [];

    /// <summary>
    /// Takes a document that has no secrets (see <c>MasterExport.CreateShareable</c>); throws when a credential is
    /// stored on a node.
    /// </summary>
    public static RemoteConnections FromDocument(ConnectionDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var copy = Cloner.Clone(doc);
        var result = new RemoteConnections
        {
            DocumentId = copy.MasterDocumentId ?? copy.DocumentId,
            Root = copy.Root,
            Accounts = [.. copy.Vault.Select(c => new RemoteAccount
            {
                Id = c.Id, Name = c.Name, Kind = c.Kind, Username = c.Username, Domain = c.Domain,
            })],
            KnownHosts = copy.KnownHosts,
        };
        result.EnsureNoSecrets();
        return result;
    }

    /// <summary>The same content as a master document, for <c>MasterExport</c>. Shares no objects with this one.</summary>
    public ConnectionDocument ToMaster() => Cloner.Clone(new ConnectionDocument
    {
        DocumentId = DocumentId,
        Root = Root,
        Vault = [.. Accounts.Select(a => new Credential
        {
            Id = a.Id, Name = a.Name, Kind = a.Kind, Username = a.Username, Domain = a.Domain,
        })],
        KnownHosts = KnownHosts,
    });

    /// <summary>Throws <see cref="InvalidDataException"/> when a node carries a credential of its own.</summary>
    public void EnsureNoSecrets()
    {
        foreach (var folder in DocumentQueries.PreOrder(Root, includeRoot: true))
        {
            Check(folder.Credentials, folder.Gateway);
            foreach (var host in folder.Hosts)
                Check(host.Credentials, host.Gateway);
        }

        static void Check(CredentialRef credentials, GatewaySettings gateway)
        {
            if (IsInline(credentials) || IsInline(gateway.Credentials))
                throw new InvalidDataException("A folder or host carries its own credential.");
        }

        static bool IsInline(CredentialRef r) => r.Inline is not null || r.Mode == CredentialMode.Custom;
    }
}

/// <summary>JSON of the server API, the same on both sides.</summary>
public static class RemoteJson
{
    public static byte[] Serialize(RemoteConnections connections)
    {
        connections.EnsureNoSecrets();
        return JsonSerializer.SerializeToUtf8Bytes(connections, ConduitJsonContext.Default.RemoteConnections);
    }

    /// <summary>Throws <see cref="InvalidDataException"/> for anything that is not a valid tree without secrets.</summary>
    public static RemoteConnections DeserializeConnections(ReadOnlySpan<byte> json)
    {
        RemoteConnections? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(json, ConduitJsonContext.Default.RemoteConnections);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Not a connection list.", ex);
        }
        if (parsed is null || parsed.DocumentId == Guid.Empty)
            throw new InvalidDataException("Not a connection list.");
        // The clone replaces null sub-objects, which the JSON may contain, by their defaults.
        var clean = Cloner.Clone(new ConnectionDocument { Root = parsed.Root, KnownHosts = parsed.KnownHosts });
        var result = new RemoteConnections
        {
            DocumentId = parsed.DocumentId,
            Root = clean.Root,
            Accounts = parsed.Accounts ?? [],
            KnownHosts = clean.KnownHosts,
        };
        if (result.Accounts.Any(a => a?.Name is null) || result.KnownHosts.Contains(null!) || HasMissingNodes(result.Root))
            throw new InvalidDataException("Not a connection list.");
        result.EnsureNoSecrets();
        return result;
    }

    private static bool HasMissingNodes(Folder folder) =>
        folder.Hosts.Contains(null!) || folder.Folders.Any(f => f is null || HasMissingNodes(f));

    public static byte[] Serialize(ServerInfo info) =>
        JsonSerializer.SerializeToUtf8Bytes(info, ConduitJsonContext.Default.ServerInfo);

    /// <summary>Throws <see cref="InvalidDataException"/> when a field is missing or the scope is not a Conduit scope.</summary>
    public static ServerInfo DeserializeInfo(ReadOnlySpan<byte> json)
    {
        ServerInfo? info;
        try
        {
            info = JsonSerializer.Deserialize(json, ConduitJsonContext.Default.ServerInfo);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Not a Conduit server.", ex);
        }
        if (info is null || !Guid.TryParse(info.TenantId, out _) || !Guid.TryParse(info.ClientId, out _)
            || !string.Equals(info.Scope, ServerInfo.ScopeFor(info.ClientId), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Not a Conduit server.");
        return info with { Name = info.Name ?? "", Version = info.Version ?? "" };
    }
}
