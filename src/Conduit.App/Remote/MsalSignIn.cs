using System.Net.Http;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;

namespace Conduit.App.Remote;

/// <summary>
/// Entra ID sign-in with MSAL and the Windows account broker (WAM). Conduit writes no token to disk: MSAL keeps them in
/// memory, and Windows remembers the account.
/// </summary>
public sealed class MsalSignIn(Func<nint> parentWindow) : IServerSignIn
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid Tenant, Guid Client), IPublicClientApplication> _apps = [];

    public async Task<ServerToken?> SignInSilentAsync(ServerLink link, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(link.Account)) return null;
        try
        {
            var app = AppFor(link);
            // After a restart the memory cache is empty; the broker then lists the accounts that Windows knows.
            var accounts = (await app.GetAccountsAsync().ConfigureAwait(false))
                .Where(a => string.Equals(a.Username, link.Account, StringComparison.OrdinalIgnoreCase)).ToList();
            var account = accounts.FirstOrDefault(a => string.Equals(a.HomeAccountId?.TenantId, link.TenantId, StringComparison.OrdinalIgnoreCase))
                ?? accounts.FirstOrDefault();
            if (account is null) return null;
            return ToToken(await app.AcquireTokenSilent([link.Scope], account).ExecuteAsync(ct).ConfigureAwait(false));
        }
        catch (MsalUiRequiredException)
        {
            return null;
        }
        catch (Exception ex) when (ex is MsalException or HttpRequestException)
        {
            throw new ServerException(ServerError.SignInUnavailable);
        }
    }

    public async Task<ServerToken> SignInAsync(ServerLink link, bool chooseAccount, CancellationToken ct)
    {
        try
        {
            var request = AppFor(link).AcquireTokenInteractive([link.Scope]);
            if (chooseAccount || string.IsNullOrEmpty(link.Account)) request = request.WithPrompt(Prompt.SelectAccount);
            else request = request.WithLoginHint(link.Account);
            return ToToken(await request.ExecuteAsync(ct).ConfigureAwait(false));
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new ServerException(ServerError.SignInCanceled);
        }
        catch (MsalException ex)
        {
            throw new ServerException(ServerError.SignInFailed, ex.ErrorCode);
        }
        catch (HttpRequestException)
        {
            throw new ServerException(ServerError.SignInUnavailable);
        }
    }

    private static ServerToken ToToken(AuthenticationResult result) => new(result.AccessToken, result.Account?.Username ?? string.Empty);

    private IPublicClientApplication AppFor(ServerLink link)
    {
        // The link comes from a file, so check again that these are plain ids: they become part of the sign-in address.
        if (!Guid.TryParse(link.TenantId, out var tenant) || !Guid.TryParse(link.ClientId, out var client)
            || !string.Equals(link.Scope, ServerInfo.ScopeFor(link.ClientId), StringComparison.OrdinalIgnoreCase))
            throw new ServerException(ServerError.NotSameServer);
        lock (_lock)
        {
            if (_apps.TryGetValue((tenant, client), out var app)) return app;
            app = PublicClientApplicationBuilder.Create(client.ToString("D"))
                .WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                .WithDefaultRedirectUri()
                .WithParentActivityOrWindow(() => parentWindow())
                .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { ListOperatingSystemAccounts = true })
                .Build();
            return _apps[(tenant, client)] = app;
        }
    }
}
