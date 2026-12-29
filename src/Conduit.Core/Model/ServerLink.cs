namespace Conduit.Core.Model;

/// <summary>
/// The connection server this file takes its folders and hosts from. Set when the file is created; the identity
/// fields never change afterwards (see <c>ServerSync.SameIdentity</c>). Holds no secrets.
/// </summary>
public sealed class ServerLink
{
    /// <summary>Base address with a trailing slash, e.g. <c>https://conduit.example.com/</c>.</summary>
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Scope { get; set; } = "";

    /// <summary>Sign-in name of the last user, as a hint for the next sign-in.</summary>
    public string? Account { get; set; }

    /// <summary>ETag of the last applied tree.</summary>
    public string? ETag { get; set; }
    public DateTimeOffset? LastRefreshUtc { get; set; }

    /// <summary>
    /// Filled-in accounts of which the user saw and accepted where they go. Later changes go through the update
    /// overview; an account that is emptied has to be accepted again.
    /// </summary>
    public List<Guid> CheckedAccounts { get; set; } = [];
}
