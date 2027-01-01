using System.Net;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Conduit.Server.Access;
using Conduit.Server.Admin;
using Conduit.Server.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

namespace Conduit.Server;

/// <summary>Builds and runs the web server.</summary>
internal static class ServerApp
{
    /// <summary>All requests from one address, before the token is checked. Colleagues can share an address.</summary>
    internal const int RequestsPerMinutePerAddress = 300;
    internal const int RequestsPerMinutePerUser = 60;

    /// <param name="overrides">Last word on the services, for tests.</param>
    public static async Task<int> RunAsync(Action<IServiceCollection>? overrides = null)
    {
        try
        {
            var sessions = new AdminSessions(TimeProvider.System);
            var restart = new RestartSignal();
            // A stop request that arrives while the web server starts again must not be lost.
            var stopping = false;
            using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => Volatile.Write(ref stopping, true));
            using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => Volatile.Write(ref stopping, true));
            do
            {
                await using var app = Build(ServerConfig.CreateBuilder(), services =>
                {
                    services.AddSingleton(sessions);   // whoever saved the settings stays signed in
                    services.AddSingleton(restart);
                    services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));
                    overrides?.Invoke(services);
                });
                await Migrator.MigrateAsync(app.Services.GetRequiredService<NpgsqlDataSource>(), CancellationToken.None);
                await app.RunAsync();
            }
            while (!Volatile.Read(ref stopping) && restart.Take());
            return 0;
        }
        catch (Exception ex) when (ex is ConfigurationException or NpgsqlException or TimeoutException or SchemaException)
        {
            await Console.Error.WriteLineAsync(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or CryptographicException or FormatException)
        {
            // Address in use, or an unusable address or certificate in the Kestrel section.
            await Console.Error.WriteLineAsync($"The server cannot start: {ex.Message}");
        }
        return 1;
    }

    /// <param name="overrides">Last word on the services, for tests.</param>
    public static WebApplication Build(WebApplicationBuilder builder, Action<IServiceCollection>? overrides = null)
    {
        var config = ServerConfig.Load(builder.Configuration);

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 16 * 1024;   // nothing here takes more
            kestrel.ConfigureHttpsDefaults(https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
        });

        var services = builder.Services;
        services.AddSingleton(config);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_ => NpgsqlDataSource.Create(config.ConnectionString));
        services.AddSingleton<IConnectionStore, ConnectionStore>();
        services.AddSingleton<ISetupCodes, SetupCodes>();
        services.AddSingleton<AdminSessions>();
        services.AddSingleton<RestartSignal>();
        services.AddSingleton<Func<ServerConfig, IGraphTokenSource>>(c => new GraphTokenSource(c));
        services.AddHttpClient<EntraCheck>(http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddProblemDetails();
        services.AddRateLimiter(_ => { });   // the limits are set where they are used, below

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options => TokenValidation.Configure(options, config));
        // Also for endpoints that forget to ask for it.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddSingleton<IGraphTokenSource, GraphTokenSource>();
        services.AddHttpClient<GraphGroupSource>(http =>
        {
            http.BaseAddress = new Uri("https://graph.microsoft.com/v1.0/");
            http.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddSingleton<IGroupSource>(s => new CachedGroupSource(
            (user, groups, ct) => s.GetRequiredService<GraphGroupSource>().GetMemberGroupsAsync(user, groups, ct),
            s.GetRequiredService<TimeProvider>()));

        overrides?.Invoke(services);

        var app = builder.Build();
        if (config.NeedsSetup)
            app.Logger.LogWarning("Colleagues cannot sign in yet. Open /admin/ with a code from the command setup-code. {Problems}",
                string.Join(" ", config.SetupProblems));
        if (config.BehindTlsProxy)
        {
            app.UseForwardedHeaders(ForwardedHeaders(config));
            app.Use(RefuseUnencrypted);
        }
        app.Use(AddSecurityHeaders);
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseRateLimiter(PerMinute(RequestsPerMinutePerAddress, http => http.Connection.RemoteIpAddress?.ToString() ?? ""));
        app.UseAuthentication();
        app.UseRateLimiter(PerMinute(RequestsPerMinutePerUser, http => http.User.FindFirst("oid")?.Value));
        app.UseAuthorization();
        Endpoints.Map(app, config);
        AdminEndpoints.Map(app, config);
        return app;
    }

    private static Task AddSecurityHeaders(HttpContext http, RequestDelegate next)
    {
        // OnStarting: the exception handler clears headers that were set before.
        http.Response.OnStarting(() =>
        {
            var headers = http.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            if (headers.ContentSecurityPolicy.Count == 0)
                headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            headers["Referrer-Policy"] = "no-referrer";
            if (headers.CacheControl.Count == 0)
                headers.CacheControl = "no-store";
            if (http.Request.IsHttps)
                headers.StrictTransportSecurity = "max-age=31536000";
            return Task.CompletedTask;
        });
        return next(http);
    }

    /// <summary>
    /// Someone who goes around the proxy would send a token in the clear. Also when the proxy is not in
    /// <c>Server:ProxyAddresses</c>, because then nothing says that the colleague's side is encrypted.
    /// </summary>
    internal static Task RefuseUnencrypted(HttpContext http, RequestDelegate next)
    {
        if (http.Request.IsHttps || http.Connection.RemoteIpAddress is not { } from || IPAddress.IsLoopback(from)
            || http.Request.Path == "/healthz")
            return next(http);
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "HTTPS is required",
            detail: "Use the https:// address. Administrator: check Server:ProxyAddresses and the X-Forwarded-Proto header of the proxy.",
            extensions: new Dictionary<string, object?> { ["code"] = "https_required" }).ExecuteAsync(http);
    }

    /// <summary>Without <c>Server:ProxyAddresses</c> only a proxy on this machine is believed.</summary>
    private static ForwardedHeadersOptions ForwardedHeaders(ServerConfig config)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
        };
        foreach (var address in config.ProxyAddresses)
            options.KnownProxies.Add(address);
        return options;
    }

    /// <param name="key">Who the request counts for; null = not counted here.</param>
    private static RateLimiterOptions PerMinute(int limit, Func<HttpContext, string?> key) => new()
    {
        RejectionStatusCode = StatusCodes.Status429TooManyRequests,
        GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => key(http) is { } k
            ? RateLimitPartition.GetFixedWindowLimiter(k,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) })
            : RateLimitPartition.GetNoLimiter("")),
    };
}
