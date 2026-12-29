using Conduit.Core.Model;
using Conduit.Core.Sharing;

namespace Conduit.Core.Remote;

/// <summary>Links a file to a server and brings the server's tree into it.</summary>
public static class ServerSync
{
    /// <summary>
    /// The address as typed, as a base address with a trailing slash. HTTPS is added when no scheme is given;
    /// plain HTTP is only accepted for this PC. Null when it is not usable.
    /// </summary>
    public static Uri? ParseAddress(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return null;
        if (uri.Host.Length == 0 || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    public static ServerLink CreateLink(Uri address, ServerInfo info) => new()
    {
        Url = address.AbsoluteUri,
        Name = info.Name,
        TenantId = info.TenantId,
        ClientId = info.ClientId,
        Scope = info.Scope,
    };

    /// <summary>True when the server still signs in at the same place as when the file was linked.</summary>
    public static bool SameIdentity(ServerLink link, ServerInfo info) =>
        string.Equals(link.TenantId, info.TenantId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(link.ClientId, info.ClientId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(link.Scope, info.Scope, StringComparison.Ordinal);

    /// <summary>What <see cref="Apply"/> would change; works on a copy.</summary>
    public static UpdatePreview Preview(ConnectionDocument local, RemoteConnections remote) =>
        MasterExport.PreviewUpdate(local, remote.ToMaster());

    /// <summary>
    /// Replaces the folders and hosts by the server's, keeps the colleague's own accounts, and adds SSH host keys for
    /// addresses that have none yet. A key the colleague already trusts is never replaced here: a difference shows up
    /// as a warning when connecting.
    /// </summary>
    public static MergeResult Apply(ConnectionDocument local, RemoteConnections remote)
    {
        var result = MasterExport.UpdateFromMaster(local, remote.ToMaster());
        var known = local.KnownHosts.Select(k => (k.Host, k.Port)).ToHashSet();
        foreach (var key in remote.ToMaster().KnownHosts)
            if (!known.Contains((key.Host, key.Port)))
                local.KnownHosts.Add(key);
        return result;
    }
}
