using System.Security.Claims;
using System.Security.Cryptography;
using Conduit.Core.Remote;
using Conduit.Server.Access;
using Conduit.Server.Storage;
using Microsoft.Net.Http.Headers;
using Npgsql;

namespace Conduit.Server;

internal static class Endpoints
{
    private const string Json = "application/json; charset=utf-8";

    public static string Version { get; } = typeof(Endpoints).Assembly.GetName().Version?.ToString(3) ?? "";

    public static void Map(WebApplication app, ServerConfig config)
    {
        app.MapGet("/healthz", HealthAsync).AllowAnonymous();
        if (config.NeedsSetup)
        {
            app.MapGet("/api/v1/{**call}", Problems.NotConfigured).AllowAnonymous();
            return;
        }
        var info = RemoteJson.Serialize(new ServerInfo(config.Name, Version, ServerInfo.CurrentApiVersion,
            config.TenantId.ToString(), config.ClientId.ToString(), config.Scope));

        app.MapGet("/api/v1/info", () => Results.Bytes(info, Json)).AllowAnonymous();
        app.MapGet("/api/v1/connections", ConnectionsAsync);   // signed in: the fallback policy
    }

    private static async Task<IResult> HealthAsync(IConnectionStore store, ILogger<ServerConfig> log, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await store.PingAsync(timeout.Token);
            return Results.Text("ok");
        }
        catch (Exception ex) when (IsDatabaseFailure(ex) || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning(ex, "The database does not answer");
            return Problems.DatabaseUnavailable();
        }
    }

    private static async Task<IResult> ConnectionsAsync(
        HttpContext http, ClaimsPrincipal user, ServerConfig config, IConnectionStore store, IGroupSource groupSource,
        ILogger<ServerConfig> log, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        try
        {
            // Read fresh every time: colleagues refresh every few minutes, and a stale copy could show removed access.
            if (await store.LoadAsync(ct) is not { } stored)
                return Problems.NoAccess();   // nothing imported yet

            var candidates = stored.Grants.Select(g => g.GroupId).ToHashSet();
            if (config.AdminGroupId is { } adminGroup)
                candidates.Add(adminGroup);
            var groups = await groupSource.GetMemberGroupsAsync(TokenValidation.UserId(user), candidates, ct);

            var isAdmin = config.AdminGroupId is { } id && groups.Contains(id);
            if (AccessFilter.Filter(stored.Connections, stored.Grants, groups, isAdmin) is not { } visible)
                return Problems.NoAccess();

            var body = RemoteJson.Serialize(visible);
            // Over the filtered content: it changes when the user's groups change, not only when the tree does.
            var etag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(body))}\"");
            http.Response.GetTypedHeaders().ETag = etag;
            var known = http.Request.GetTypedHeaders().IfNoneMatch;
            return known.Any(k => k.Compare(etag, useStrongComparison: false))
                ? Results.StatusCode(StatusCodes.Status304NotModified)
                : Results.Bytes(body, Json);
        }
        catch (GroupsUnavailableException ex)
        {
            log.LogWarning(ex, "Group membership cannot be checked");
            return Problems.GroupsUnavailable();
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            log.LogError(ex, "The database cannot be read");
            return Problems.DatabaseUnavailable();
        }
    }

    private static bool IsDatabaseFailure(Exception ex) => ex is NpgsqlException or TimeoutException;
}
