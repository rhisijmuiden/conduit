using Microsoft.Identity.Client;

namespace Conduit.Server.Access;

internal interface IGraphTokenSource
{
    /// <exception cref="GroupsUnavailableException"/>
    Task<string> GetTokenAsync(CancellationToken ct);
}

/// <summary>Signs the server itself in to Microsoft Graph. MSAL caches the token until it is about to expire.</summary>
internal sealed class GraphTokenSource : IGraphTokenSource
{
    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];
    private readonly IConfidentialClientApplication _app;

    public GraphTokenSource(ServerConfig config)
    {
        var builder = ConfidentialClientApplicationBuilder.Create(config.ClientId.ToString())
            .WithAuthority($"https://login.microsoftonline.com/{config.TenantId}");
        _app = (config.ClientCertificate is { } certificate
            ? builder.WithCertificate(certificate)
            : builder.WithClientSecret(config.ClientSecret)).Build();
    }

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return (await _app.AcquireTokenForClient(Scopes).ExecuteAsync(timeout.Token)).AccessToken;
        }
        catch (MsalException ex)
        {
            // Only the code: the message can hold details of the sign-in request.
            throw new GroupsUnavailableException($"The server cannot sign in to Microsoft Graph ({ex.ErrorCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new GroupsUnavailableException("The Microsoft sign-in service cannot be reached.", ex);
        }
    }
}
