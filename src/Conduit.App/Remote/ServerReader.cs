using Conduit.Core.Model;
using Conduit.Core.Remote;

namespace Conduit.App.Remote;

public enum SignInMode
{
    /// <summary>Never shows a window.</summary>
    Silent,

    /// <summary>The user clicked Sign in.</summary>
    Interactive,

    /// <summary>The user clicked Sign in to use another account.</summary>
    ChooseAccount,
}

/// <param name="Tree">Null = not changed since the last refresh, or no access.</param>
/// <param name="HasAccess">False = signed in as <paramref name="Account"/>, but no folder is shared with this user.</param>
public sealed record ServerReadResult(ServerTree? Tree, string Account, bool HasAccess = true);

/// <summary>
/// One read of the server, in the only safe order: check that the address still is the linked server, then sign in, then
/// send the token.
/// </summary>
public sealed class ServerReader(IServerClient client, IServerSignIn signIn, ApprovedServers approved)
{
    /// <summary>What the address says about itself; refuses an API version this client does not know.</summary>
    public async Task<ServerInfo> GetInfoAsync(Uri address, CancellationToken ct)
    {
        var info = await client.GetInfoAsync(address, ct);
        return info.ApiVersion == ServerInfo.CurrentApiVersion ? info : throw new ServerException(ServerError.UnsupportedVersion);
    }

    /// <param name="documentId">The connection list this file is linked to; null while linking.</param>
    public async Task<ServerReadResult> ReadAsync(ServerLink link, Guid? documentId, SignInMode mode, CancellationToken ct)
    {
        if (ServerSync.ParseAddress(link.Url) is not { } address) throw new ServerException(ServerError.NotSameServer);
        // The address comes from the file. One that this PC never signed in to gets nothing until the user agreed to it.
        if (mode == SignInMode.Silent && !approved.Contains(address)) throw new ServerException(ServerError.SignInNeeded);
        if (!ServerSync.SameIdentity(link, await GetInfoAsync(address, ct))) throw new ServerException(ServerError.NotSameServer);

        var token = mode == SignInMode.Silent
            ? await signIn.SignInSilentAsync(link, ct) ?? throw new ServerException(ServerError.SignInNeeded)
            : await signIn.SignInAsync(link, mode == SignInMode.ChooseAccount, ct);
        if (mode != SignInMode.Silent) approved.Add(address);

        // Another user sees other folders: always ask for the whole list then.
        var etag = string.Equals(token.Account, link.Account, StringComparison.OrdinalIgnoreCase) ? link.ETag : null;
        ServerTree? tree;
        try
        {
            tree = await client.GetConnectionsAsync(address, token.AccessToken, etag, ct);
        }
        catch (ServerException ex) when (ex.Error == ServerError.NoAccess)
        {
            return new ServerReadResult(null, token.Account, HasAccess: false);
        }
        if (tree is not null && documentId is { } expected && tree.Connections.DocumentId != expected)
            throw new ServerException(ServerError.NotSameServer);
        return new ServerReadResult(tree, token.Account);
    }
}

/// <summary>What the app needs to talk to servers; tests pass fakes.</summary>
/// <param name="FilesFolder">Folder for files that are linked to a server.</param>
public sealed record ServerServices(IServerClient Client, IServerSignIn SignIn, string FilesFolder, TimeProvider Clock, ApprovedServers Approved)
{
    public ServerReader Reader { get; } = new(Client, SignIn, Approved);
}
