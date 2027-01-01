using Conduit.Core.Model;

namespace Conduit.Core.Resolution;

/// <summary>A host that uses an account: to sign in to the host itself, to its gateway, or both.</summary>
/// <param name="Path">Names of the folders above the host, from the top down.</param>
/// <param name="ForGateway">The account is (also) used to sign in to <paramref name="Connection"/>'s gateway.</param>
public sealed record AccountDestination(ResolvedConnection Connection, IReadOnlyList<string> Path, bool ForHost, bool ForGateway);

/// <summary>Where the accounts of a file linked to a server really go.</summary>
public static class AccountDestinations
{
    /// <summary>Every host that uses the account, with inherited accounts and gateways resolved, in tree order.</summary>
    public static IReadOnlyList<AccountDestination> Of(ConnectionDocument doc, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var result = new List<AccountDestination>();
        Add(doc.Root, []);
        return result;

        void Add(Folder folder, IReadOnlyList<Folder> above)
        {
            List<Folder> path = [.. above, folder];
            foreach (var host in folder.Hosts)
            {
                var c = ConnectionResolver.Resolve(doc, host, path);
                var forHost = c.Credentials.Credential?.Id == accountId;
                var forGateway = c.Gateway is { Enabled: true, Credentials.Credential: { } gw } && gw.Id == accountId;
                if (forHost || forGateway)
                    result.Add(new AccountDestination(c, [.. path.Skip(1).Select(f => f.Name)], forHost, forGateway));
            }
            foreach (var child in folder.Folders)
                Add(child, path);
        }
    }

    /// <summary>
    /// An account without a secret has to be accepted again: while it is empty, new hosts come in without a review, and
    /// a file made by someone else could say that it was accepted.
    /// </summary>
    public static void ForgetEmpty(ConnectionDocument doc) =>
        doc.Server?.CheckedAccounts.RemoveAll(id => doc.FindVaultCredential(id) is not { HasSecret: true });

    /// <summary>
    /// Stored accounts this connection would use, of which the user never saw where they go. Always empty for a file
    /// without a server: there the user chose every destination.
    /// </summary>
    public static IReadOnlyList<Credential> Unchecked(ConnectionDocument doc, ResolvedConnection connection)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(connection);
        if (doc.Server is not { } link) return [];
        return new[] { connection.Credentials.Credential, connection.Gateway.Enabled ? connection.Gateway.Credentials?.Credential : null }
            .OfType<Credential>()
            .Where(c => c.HasSecret && !link.CheckedAccounts.Contains(c.Id))
            .DistinctBy(c => c.Id).ToList();
    }
}
