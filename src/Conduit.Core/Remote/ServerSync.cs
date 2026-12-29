using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Serialization;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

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

    /// <summary>What <see cref="Apply"/> would change; works on a copy. Always call this first.</summary>
    /// <exception cref="CorruptFileException">Also when the result could not be saved and opened again.</exception>
    public static UpdatePreview Preview(ConnectionDocument local, RemoteConnections remote)
    {
        var preview = MasterExport.PreviewUpdate(local, remote.ToMaster());
        var result = Cloner.Clone(local);
        Apply(result, remote);
        ConnectionFile.EnsureStorable(result);
        return preview;
    }

    /// <summary>
    /// Replaces the folders and hosts by the server's, keeps the colleague's own accounts, and takes over the server's
    /// keys of its SSH hosts. Those only help with the question at the first connection
    /// (<see cref="HostKeyStatus.Vouched"/>); a key the colleague trusts is never replaced here.
    /// </summary>
    public static MergeResult Apply(ConnectionDocument local, RemoteConnections remote)
    {
        var master = remote.ToMaster();
        var ssh = master.EnumerateHosts().Where(h => h.Host.Protocol == Protocol.Ssh)
            .Select(h => (Host: h.Host.Address?.Trim().ToLowerInvariant(), Port: h.Host.Port ?? ConnectionResolver.DefaultSshPort)).ToHashSet();
        var result = MasterExport.UpdateFromMaster(local, master);
        // While an account is empty, new hosts come in without a review.
        local.Server?.CheckedAccounts.RemoveAll(id => local.FindVaultCredential(id) is not { HasSecret: true });
        local.KnownHosts.RemoveAll(k => k.FromServer);
        var own = local.KnownHosts.Select(k => (k.Host, k.Port)).ToHashSet();
        foreach (var key in master.KnownHosts.Where(k => ssh.Contains((k.Host, k.Port)) && !own.Contains((k.Host, k.Port)))
                     .DistinctBy(k => (k.Host, k.Port, k.Fingerprint)))
        {
            key.FromServer = true;
            local.KnownHosts.Add(key);
        }
        return result;
    }
}
