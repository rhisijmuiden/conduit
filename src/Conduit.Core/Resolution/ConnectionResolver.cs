using Conduit.Core.Model;

namespace Conduit.Core.Resolution;

/// <param name="Kind">Mode of the setting that won. Inherit = nothing is set anywhere.</param>
public sealed record ResolvedCredential(Credential? Credential, bool MustPrompt, string SourceDescription, Guid? SourceFolderId,
    CredentialMode Kind = CredentialMode.Inherit);

public sealed record ResolvedGateway(bool Enabled, string? Host, int Port, ResolvedCredential? Credentials, bool BypassForLocal, Guid? SourceFolderId);

public sealed record ResolvedConnection(HostEntry Host, string Address, int Port, ResolvedCredential Credentials, ResolvedGateway Gateway);

/// <summary>
/// Resolves inherited credentials and gateway settings for a host.
/// <para>Rules:</para>
/// <list type="bullet">
/// <item>Inherit asks the parent folder; Inherit on the root means "nothing set": credentials =&gt; MustPrompt, gateway =&gt; Off.</item>
/// <item>MustPrompt is true for Ask, for a missing vault slot / inline credential, and for a credential without password and key.
///       In the last case Credential is still filled so the UI can pre-fill username and show the slot name.</item>
/// <item>Gateway only applies to RDP. UseConnectionCredentials =&gt; gateway uses the connection's resolved credentials.</item>
/// <item>Gateway credentials with Mode Inherit walk up from the node that enabled the gateway, looking at the ancestors'
///       Gateway.Credentials (whatever their gateway mode); root Inherit =&gt; MustPrompt.</item>
/// </list>
/// SourceFolderId is the folder the setting came from, or null when it came from the host itself.
/// </summary>
public static class ConnectionResolver
{
    public const int DefaultRdpPort = 3389;
    public const int DefaultSshPort = 22;
    public const int DefaultVncPort = 5900;

    public static ResolvedConnection Resolve(ConnectionDocument doc, Guid hostId)
    {
        ArgumentNullException.ThrowIfNull(doc);
        // One walk: the path ends at the host's parent folder.
        var path = new List<Folder>();
        HostEntry? host = null;
        if (Search(doc.Root, hostId, path))
        {
            foreach (var h in path[^1].Hosts)
            {
                if (h.Id == hostId)
                {
                    host = h;
                    break;
                }
            }
        }
        if (host is null)
            throw new KeyNotFoundException($"Host {hostId} not found.");
        return Resolve(doc, host, path);
    }

    /// <summary>For callers that already walk the tree. <paramref name="path"/>: folders from the root to the host's parent.</summary>
    internal static ResolvedConnection Resolve(ConnectionDocument doc, HostEntry host, IReadOnlyList<Folder> path)
    {
        var credentials = ResolveCredentials(doc, host.Credentials, host.Name, path, startIndex: path.Count - 1, sourceFolderId: null);
        var gateway = host.Protocol == Protocol.Rdp
            ? ResolveGateway(doc, host, path, credentials)
            : Disabled;

        return new ResolvedConnection(host, host.Address, host.Port ?? DefaultPort(host.Protocol), credentials, gateway);
    }

    /// <summary>Folders from the root down to the node's parent. Empty for the root itself.</summary>
    public static IReadOnlyList<Folder> PathTo(ConnectionDocument doc, Guid nodeId)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Root.Id == nodeId)
            return [];

        var stack = new List<Folder>();
        if (Search(doc.Root, nodeId, stack))
            return stack;
        throw new KeyNotFoundException($"Node {nodeId} not found.");
    }

    public static int DefaultPort(Protocol protocol) => protocol switch
    {
        Protocol.Rdp => DefaultRdpPort,
        Protocol.Ssh => DefaultSshPort,
        Protocol.Vnc => DefaultVncPort,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
    };

    private static readonly ResolvedGateway Disabled = new(false, null, 443, null, false, null);

    private static bool Search(Folder folder, Guid id, List<Folder> stack)
    {
        stack.Add(folder);
        foreach (var host in folder.Hosts)
            if (host.Id == id)
                return true;
        foreach (var child in folder.Folders)
            if (child.Id == id)
                return true;
        foreach (var child in folder.Folders)
            if (Search(child, id, stack))
                return true;
        stack.RemoveAt(stack.Count - 1);
        return false;
    }

    /// <summary>
    /// Resolves <paramref name="start"/>; when it inherits, walks <paramref name="path"/> from <paramref name="startIndex"/> up to the root.
    /// </summary>
    private static ResolvedCredential ResolveCredentials(
        ConnectionDocument doc, CredentialRef start, string startName, IReadOnlyList<Folder> path, int startIndex, Guid? sourceFolderId,
        Func<Folder, CredentialRef>? selector = null)
    {
        selector ??= f => f.Credentials;
        var current = start;
        var name = startName;
        var source = sourceFolderId;
        var index = startIndex;

        while (current.Mode == CredentialMode.Inherit)
        {
            if (index < 0)
                return new ResolvedCredential(null, true, "Not set", null);
            var folder = path[index--];
            current = selector(folder);
            name = folder.Name.Length == 0 ? "/" : folder.Name;
            source = folder.Id;
        }

        var where = source is null ? $"host '{name}'" : $"folder '{name}'";
        switch (current.Mode)
        {
            case CredentialMode.Ask:
                return new ResolvedCredential(null, true, $"Ask (from {where})", source, current.Mode);

            case CredentialMode.Vault:
                var slot = current.VaultId is { } vaultId ? doc.FindVaultCredential(vaultId) : null;
                if (slot is null)
                    return new ResolvedCredential(null, true, $"Missing vault credential (from {where})", source, current.Mode);
                return new ResolvedCredential(slot, !slot.HasSecret, $"Vault '{slot.Name}' (from {where})", source, current.Mode);

            case CredentialMode.Custom:
                var inline = current.Inline;
                return new ResolvedCredential(inline, inline is null || !inline.HasSecret, $"Custom (on {where})", source, current.Mode);

            default:
                throw new InvalidOperationException($"Unknown credential mode {current.Mode}.");
        }
    }

    private static ResolvedGateway ResolveGateway(ConnectionDocument doc, HostEntry host, IReadOnlyList<Folder> path, ResolvedCredential connectionCredentials)
    {
        var settings = host.Gateway;
        Guid? source = null;
        var index = path.Count - 1;   // next folder to ask

        while (settings.Mode == GatewayMode.Inherit)
        {
            if (index < 0)
                return Disabled;
            var folder = path[index--];
            settings = folder.Gateway;
            source = folder.Id;
        }

        if (settings.Mode == GatewayMode.Off)
            return Disabled with { SourceFolderId = source };

        ResolvedCredential gatewayCredentials;
        if (settings.UseConnectionCredentials)
        {
            gatewayCredentials = connectionCredentials;
        }
        else
        {
            // index now points at the parent of the node that defined the gateway.
            var definedOn = source is null ? $"{host.Name}" : path[index + 1].Name;
            gatewayCredentials = ResolveCredentials(doc, settings.Credentials, definedOn, path, index, source, f => f.Gateway.Credentials);
        }

        return new ResolvedGateway(true, settings.Host, settings.Port, gatewayCredentials, settings.BypassForLocal, source);
    }
}
