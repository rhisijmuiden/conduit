using Conduit.Core.Remote;

namespace Conduit.App.Remote;

/// <summary>Everything that can go wrong with a server or with signing in. The UI has a text for each value.</summary>
public enum ServerError
{
    /// <summary>No answer: network, DNS, VPN or a timeout.</summary>
    Unreachable,

    /// <summary>The TLS certificate is not trusted on this PC.</summary>
    Untrusted,

    /// <summary>The server answers, but cannot help now (5xx, too many requests).</summary>
    Unavailable,

    /// <summary>Not a Conduit server, or an answer this version cannot read.</summary>
    InvalidResponse,

    /// <summary>The server speaks another version of the API.</summary>
    UnsupportedVersion,

    /// <summary>The address now reports another tenant, app or connection list than the file was linked to.</summary>
    NotSameServer,

    SignInNeeded,

    /// <summary>Microsoft cannot be reached.</summary>
    SignInUnavailable,
    SignInFailed,
    SignInCanceled,

    /// <summary>Signed in, but none of the user's groups may see a folder.</summary>
    NoAccess,
}

/// <param name="code">Short error code of the sign-in service, safe to show. Never a server text.</param>
public sealed class ServerException(ServerError error, string? code = null) : Exception(error.ToString())
{
    public ServerError Error { get; } = error;

    public string? Code { get; } = code;
}

public sealed record ServerTree(RemoteConnections Connections, string? ETag);

/// <summary>The server API. Failures are always a <see cref="ServerException"/> (or a cancellation).</summary>
public interface IServerClient
{
    Task<ServerInfo> GetInfoAsync(Uri address, CancellationToken ct);

    /// <summary>
    /// Null = not changed since <paramref name="etag"/>. Call <see cref="GetInfoAsync"/> first and compare the identity:
    /// the token may only go to the server it was made for.
    /// </summary>
    Task<ServerTree?> GetConnectionsAsync(Uri address, string accessToken, string? etag, CancellationToken ct);
}
