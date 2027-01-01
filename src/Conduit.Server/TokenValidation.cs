using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Conduit.Server;

/// <summary>Accepts only Entra ID tokens that a user of the configured tenant got for this server.</summary>
internal static class TokenValidation
{
    public const string RequiredScope = "access_as_user";
    private const string KeysUnavailable = "Conduit.KeysUnavailable";

    public static void Configure(JwtBearerOptions options, ServerConfig config)
    {
        var authority = $"https://login.microsoftonline.com/{config.TenantId}/v2.0";
        options.Authority = authority;
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;   // the reason goes to the log, not to the caller
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = authority,
            ValidAudience = config.ClientId.ToString(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromMinutes(2),
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (Refusal(context.Principal!, config.TenantId) is { } reason)
                    context.Fail(reason);
                return Task.CompletedTask;
            },
            OnAuthenticationFailed = CheckSigningKeysAsync,
            OnChallenge = async context =>
            {
                if (!context.HttpContext.Items.ContainsKey(KeysUnavailable)) return;
                context.HandleResponse();
                await Problems.GroupsUnavailable().ExecuteAsync(context.HttpContext);
            },
        };
    }

    public static Guid UserId(System.Security.Claims.ClaimsPrincipal user) => Guid.Parse(user.FindFirst("oid")!.Value);

    private static string? Refusal(System.Security.Claims.ClaimsPrincipal user, Guid tenantId)
    {
        if (!Guid.TryParse(user.FindFirst("tid")?.Value, out var tid) || tid != tenantId)
            return "The token is for another tenant.";
        // App-only tokens have roles instead of scp.
        if (user.FindFirst("scp")?.Value.Split(' ').Contains(RequiredScope, StringComparer.Ordinal) != true)
            return $"The token does not have the scope {RequiredScope}.";
        if (!Guid.TryParse(user.FindFirst("oid")?.Value, out var oid) || oid == Guid.Empty)
            return "The token has no user id.";
        return null;
    }

    /// <summary>
    /// When Microsoft's signing keys cannot be loaded, every token fails. That is not the user's fault: answer 503,
    /// so the client keeps its last tree instead of asking to sign in again.
    /// </summary>
    private static async Task CheckSigningKeysAsync(AuthenticationFailedContext context)
    {
        if (context.Options.ConfigurationManager is not { } manager) return;
        try
        {
            await manager.GetConfigurationAsync(context.HttpContext.RequestAborted);   // cached after the first success
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.HttpContext.RequestServices.GetRequiredService<ILogger<ServerConfig>>()
                .LogWarning(ex, "The signing keys of Microsoft cannot be loaded, so nobody can sign in");
            context.HttpContext.Items[KeysUnavailable] = true;
            context.Fail("The signing keys of Microsoft cannot be loaded.");   // otherwise the handler can throw
        }
    }
}
