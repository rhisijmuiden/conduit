using Npgsql;

namespace Conduit.Server.Admin;

/// <summary>
/// The settings page: which Microsoft 365 tenant, app registration and administrator group the server uses. Opened with a
/// one-time code from the command <c>setup-code</c>. It never sends the client secret back.
/// </summary>
internal static class AdminEndpoints
{
    /// <summary>Another site cannot send this header without permission, and the cookie is SameSite=Strict too.</summary>
    internal const string RequestHeader = "X-Conduit-Admin";
    private const string PagePolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; "
        + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    internal sealed record CodeRequest(string? Code);
    internal sealed record SettingsRequest(string? Name, string? Tenant, string? ClientId, string? ClientSecret, string? AdminGroupId);
    internal sealed record GroupsRequest(string? Tenant, string? ClientId, string? ClientSecret, string? Search);

    public static void Map(WebApplication app, ServerConfig config)
    {
        if (config.SettingsPath is null) return;

        app.MapGet("/", () => Results.Redirect("/admin/")).AllowAnonymous();
        foreach (var (path, file, type) in new[]
                 {
                     ("/admin/", "index.html", "text/html; charset=utf-8"), ("/admin/app.js", "app.js", "text/javascript; charset=utf-8"),
                     ("/admin/app.css", "app.css", "text/css; charset=utf-8"), ("/admin/logo.svg", "logo.svg", "image/svg+xml"),
                 })
        {
            var content = ReadPage(file);
            app.MapGet(path, (HttpContext http) =>
            {
                http.Response.Headers.ContentSecurityPolicy = PagePolicy;
                http.Response.Headers.CacheControl = "no-cache";
                return Results.Bytes(content, type);
            }).AllowAnonymous();
        }

        var api = app.MapGroup("/admin/api").AllowAnonymous().AddEndpointFilter(async (context, next) =>
            context.HttpContext.Request.Headers.ContainsKey(RequestHeader) ? await next(context) : Problem(400, "bad_request"));
        api.MapPost("/session", SignInAsync);
        api.MapDelete("/session", SignOut);

        var open = api.MapGroup("").AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<AdminSessions>()
                .IsValid(context.HttpContext.Request.Cookies[AdminSessions.Cookie])
                ? await next(context)
                : Problem(401, "session_needed"));
        open.MapGet("/settings", (IConfiguration values) => Show(config, values));
        open.MapPost("/settings", SaveAsync);
        open.MapPost("/groups", FindGroupsAsync);
    }

    private static async Task<IResult> SignInAsync(HttpContext http, CodeRequest request, ISetupCodes codes, AdminSessions sessions,
        ILogger<AdminSettings> log, CancellationToken ct)
    {
        try
        {
            if (!await codes.RedeemAsync(request.Code ?? "", ct))
            {
                log.LogWarning("Wrong setup code from {Address}", http.Connection.RemoteIpAddress);
                return Problem(403, "code_wrong");
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            log.LogError(ex, "The database cannot be read");
            return Problems.DatabaseUnavailable();
        }
        log.LogInformation("Settings page opened from {Address}", http.Connection.RemoteIpAddress);
        http.Response.Cookies.Append(AdminSessions.Cookie, sessions.Start(), CookieOptions());
        return Results.NoContent();
    }

    private static IResult SignOut(HttpContext http, AdminSessions sessions)
    {
        sessions.End(http.Request.Cookies[AdminSessions.Cookie]);
        http.Response.Cookies.Delete(AdminSessions.Cookie, CookieOptions());
        return Results.NoContent();
    }

    private static CookieOptions CookieOptions() =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true };

    private static IResult Show(ServerConfig config, IConfiguration values) => Results.Json(new
    {
        config.Name,
        Version = Endpoints.Version,
        Configured = !config.NeedsSetup,
        Tenant = values["Entra:TenantId"],
        ClientId = values["Entra:ClientId"],
        AdminGroupId = values["Entra:AdminGroupId"],
        AdminGroupName = values["Entra:AdminGroupName"],
        HasSecret = config.ClientSecret is not null,
        HasCertificate = config.ClientCertificate is not null,
    });

    private static async Task<IResult> FindGroupsAsync(GroupsRequest request, ServerConfig config, EntraCheck entra, CancellationToken ct)
    {
        try
        {
            var search = request.Search?.Trim() ?? "";
            if (search.Length is 0 or > 100) return Problem(400, "bad_request");
            var trial = await TrialAsync(config, entra, request.Tenant, request.ClientId, request.ClientSecret, null, ct);
            return Results.Json(await entra.FindGroupsAsync(trial, search, ct));
        }
        catch (EntraCheckException ex)
        {
            return Problem(422, ex.Code, ex.Detail);
        }
    }

    /// <summary>Tries the settings first: a typing mistake must not lock everyone out.</summary>
    private static async Task<IResult> SaveAsync(HttpContext http, SettingsRequest request, ServerConfig config, EntraCheck entra,
        RestartSignal restart, IHostApplicationLifetime lifetime, ILogger<AdminSettings> log, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100 || name.Any(char.IsControl)) return Problem(422, "name_invalid");
        // Configuration ignores case in these names, also where the system does not.
        var variables = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (SettingsFile.Keys.Select(k => k.Replace(":", "__")).FirstOrDefault(variables.Contains) is { } variable)
            return Problem(409, "set_elsewhere", variable);
        try
        {
            Guid? group = null;
            if (!string.IsNullOrWhiteSpace(request.AdminGroupId))
                group = Guid.TryParse(request.AdminGroupId, out var id) && id != Guid.Empty ? id : throw new EntraCheckException("group_unknown");
            var trial = await TrialAsync(config, entra, request.Tenant, request.ClientId, request.ClientSecret, group, ct);
            var found = await entra.TestAsync(trial, ct);
            await SettingsFile.SaveAsync(config.SettingsPath!,
                new AdminSettings(name, trial.TenantId, trial.ClientId, trial.ClientSecret, group, found?.Name), ct);
        }
        catch (EntraCheckException ex)
        {
            return Problem(422, ex.Code, ex.Detail);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogError(ex, "The settings file cannot be written");
            return Problem(500, "file_not_writable");
        }
        log.LogInformation("Settings changed from {Address}; the server starts again with them", http.Connection.RemoteIpAddress);
        restart.Request();
        http.Response.OnCompleted(() =>
        {
            lifetime.StopApplication();
            return Task.CompletedTask;
        });
        return Results.NoContent();
    }

    private static async Task<ServerConfig> TrialAsync(ServerConfig config, EntraCheck entra, string? tenant, string? client, string? secret,
        Guid? group, CancellationToken ct)
    {
        if (!Guid.TryParse(client, out var clientId) || clientId == Guid.Empty) throw new EntraCheckException("client_invalid");
        secret = string.IsNullOrWhiteSpace(secret) ? config.ClientSecret : secret.Trim();
        if (secret is null && config.ClientCertificate is null) throw new EntraCheckException("secret_missing");
        return config.With(await entra.FindTenantAsync(tenant ?? "", ct), clientId, secret, group);
    }

    private static IResult Problem(int status, string code, string? detail = null) =>
        Results.Problem(statusCode: status, title: code, detail: detail, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static byte[] ReadPage(string file)
    {
        using var stream = typeof(AdminEndpoints).Assembly.GetManifestResourceStream($"Admin.{file}")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
