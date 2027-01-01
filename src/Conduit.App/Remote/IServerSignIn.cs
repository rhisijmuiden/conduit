using Conduit.Core.Model;

namespace Conduit.App.Remote;

/// <summary>Access token for the server API. A class on purpose: a record would print the token.</summary>
public sealed class ServerToken(string accessToken, string account)
{
    public string AccessToken { get; } = accessToken;

    /// <summary>Sign-in name of the user, e.g. <c>piet@example.com</c>.</summary>
    public string Account { get; } = account;
}

/// <summary>Signs in with Microsoft Entra ID. Failures are always a <see cref="ServerException"/> (or a cancellation).</summary>
public interface IServerSignIn
{
    /// <summary>Never shows anything. Null = the user has to sign in.</summary>
    Task<ServerToken?> SignInSilentAsync(ServerLink link, CancellationToken ct);

    /// <summary>Shows the sign-in window: only call this after a click.</summary>
    /// <param name="chooseAccount">Let the user pick another account than the last one.</param>
    Task<ServerToken> SignInAsync(ServerLink link, bool chooseAccount, CancellationToken ct);
}
