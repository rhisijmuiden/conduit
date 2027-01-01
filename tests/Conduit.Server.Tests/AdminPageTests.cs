using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Conduit.Server.Access;
using Conduit.Server.Admin;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Conduit.Server.Tests;

/// <summary>The whole program: from no settings to a server that answers, without a new process.</summary>
public sealed class FirstStartTests(Database db) : IClassFixture<Database>, IDisposable
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("conduit-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>Gives the test the lifetime of the server that runs now.</summary>
    private sealed class Watch(IHostApplicationLifetime lifetime, Action<IHostApplicationLifetime> started) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) { started(lifetime); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Saved_settings_are_used_at_once_and_the_page_stays_open()
    {
        await db.ResetAsync();
        var port = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var address = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
        port.Stop();
        var config = Path.Combine(_folder.FullName, "config.json");
        await System.IO.File.WriteAllTextAsync(config, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["ConnectionStrings:Conduit"] = db.ConnectionString, ["Kestrel:Endpoints:Web:Url"] = address,
            ["Server:SettingsFile"] = Path.Combine(_folder.FullName, "settings.json"),
        }), Ct);
        Environment.SetEnvironmentVariable(ServerConfig.ConfigFileVariable, config);
        try
        {
            var microsoft = new AdminPageTests.Microsoft();
            IHostApplicationLifetime? lifetime = null;
            var starts = 0;
            var run = Task.Run(() => ServerApp.RunAsync(services =>
            {
                services.AddSingleton<Func<ServerConfig, IGraphTokenSource>>(_ => microsoft);
                services.AddHttpClient<EntraCheck>().ConfigurePrimaryHttpMessageHandler(() => microsoft).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
                services.AddHostedService(s => new Watch(s.GetRequiredService<IHostApplicationLifetime>(), l => { lifetime = l; starts++; }));
            }), Ct);

            using var http = new HttpClient { BaseAddress = new Uri(address) };
            http.DefaultRequestHeaders.Add(AdminEndpoints.RequestHeader, "1");
            await UntilAsync(http, "healthz", HttpStatusCode.OK, run);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("api/v1/info", Ct)).StatusCode);

            var code = await new SetupCodes(db.Source).CreateAsync(Ct);
            var opened = await http.PostAsJsonAsync("admin/api/session", new { code }, Ct);
            http.DefaultRequestHeaders.Add("Cookie", opened.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
            var saved = await http.PostAsJsonAsync("admin/api/settings", new
            {
                name = "First", tenant = "contoso.example", clientId = ServerConfigTests.Client, clientSecret = "x", adminGroupId = ServerConfigTests.AdminGroup,
            }, Ct);
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            await UntilAsync(http, "api/v1/info", HttpStatusCode.OK, run);
            Assert.Contains("First", await http.GetStringAsync("api/v1/info", Ct));
            Assert.Contains("Admins", await http.GetStringAsync("admin/api/settings", Ct));   // still signed in
            Assert.Equal(2, starts);

            lifetime!.StopApplication();
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(15), Ct));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ServerConfig.ConfigFileVariable, null);
        }
    }

    private static async Task UntilAsync(HttpClient http, string path, HttpStatusCode status, Task run)
    {
        for (var i = 0; i < 100 && !run.IsCompleted; i++)
        {
            try
            {
                if ((await http.GetAsync(path, Ct)).StatusCode == status) return;
            }
            catch (HttpRequestException)
            {
                // starting
            }
            await Task.Delay(100, Ct);
        }
        Assert.Fail($"{path} did not answer {status}.");
    }
}

/// <summary>The settings page with a fake Microsoft.</summary>
public sealed class AdminPageTests : IDisposable
{
    private const string Code = "AAAAA-BBBBB-CCCCC-DDDDD";
    private const string Secret = "s3cret-new";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("conduit-test-");
    private string File => Path.Combine(_folder.FullName, "settings.json");

    public void Dispose() => _folder.Delete(recursive: true);

    private sealed class Codes : ISetupCodes
    {
        private bool _used;
        public Task<bool> RedeemAsync(string code, CancellationToken ct)
        {
            var good = !_used && code == Code;
            _used |= good;
            return Task.FromResult(good);
        }
    }

    internal sealed class Microsoft : HttpMessageHandler, IGraphTokenSource
    {
        public static readonly Guid Team = Guid.NewGuid();   // a Microsoft 365 group with the same name
        public List<string> Asked { get; } = [];
        public List<ServerConfig> Tried { get; } = [];
        public string Roles { get; set; } = """["GroupMember.Read.All","User.ReadBasic.All"]""";
        public bool RefuseSignIn { get; set; }

        public Task<string> GetTokenAsync(CancellationToken ct) => RefuseSignIn
            ? throw new GroupsUnavailableException("The server cannot sign in to Microsoft Graph (invalid_client).")
            : Task.FromResult($"{Part("""{"alg":"none"}""")}.{Part($$"""{"roles":{{Roles}}}""")}.");

        private static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Asked.Add(url);
            var json = url.Contains("/contoso.example/") ? $$"""{"issuer":"https://login.microsoftonline.com/{{ServerConfigTests.Tenant}}/v2.0"}"""
                : url.Contains($"/groups/{ServerConfigTests.AdminGroup}?") ? $$"""{"id":"{{ServerConfigTests.AdminGroup}}","displayName":"Admins","securityEnabled":true,"groupTypes":[]}"""
                : url.Contains($"/groups/{Team}?") ? $$"""{"id":"{{Team}}","displayName":"Admins","securityEnabled":true,"groupTypes":["Unified"]}"""
                : url.Contains("/groups?") ? $$"""{"value":[{"id":"{{ServerConfigTests.AdminGroup}}","displayName":"Admins","securityEnabled":true,"groupTypes":[]},{"id":"{{Team}}","displayName":"Admins","securityEnabled":true,"groupTypes":["Unified"]}]}"""
                : null;
            return Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Server : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public Microsoft Microsoft { get; } = new();
        public HttpClient Http { get; }
        public RestartSignal Restart => _app.Services.GetRequiredService<RestartSignal>();
        public CancellationToken Stopping => _app.Lifetime.ApplicationStopping;

        public Server(Dictionary<string, string?> settings)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            _app = ServerApp.Build(builder, services =>
            {
                services.AddSingleton<ISetupCodes>(new Codes());
                services.AddSingleton<Func<ServerConfig, IGraphTokenSource>>(c => { Microsoft.Tried.Add(c); return Microsoft; });
                services.AddHttpClient<EntraCheck>().ConfigurePrimaryHttpMessageHandler(() => Microsoft);
            });
            _app.Start();
            Http = _app.GetTestClient();
            Http.BaseAddress = new Uri("https://conduit.example.com/");
            Http.DefaultRequestHeaders.Add(AdminEndpoints.RequestHeader, "1");
        }

        public async Task OpenAsync()
        {
            var response = await Http.PostAsJsonAsync("admin/api/session", new { code = Code }, Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
            foreach (var part in new[] { "__Host-", "secure", "httponly", "samesite=strict", "path=/" })
                Assert.Contains(part, cookie, StringComparison.OrdinalIgnoreCase);
            Http.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await _app.DisposeAsync();
        }
    }

    private Dictionary<string, string?> Empty() => new()
    {
        ["ConnectionStrings:Conduit"] = "Host=127.0.0.1;Username=conduit", ["Server:SettingsFile"] = File,
    };

    private Dictionary<string, string?> Configured() => new(ServerConfigTests.Valid()) { ["Server:SettingsFile"] = File };

    private static object Settings(string? secret = Secret, string tenant = "contoso.example", string? group = null, string name = "Acme") => new
    {
        name, tenant, clientId = ServerConfigTests.Client, clientSecret = secret, adminGroupId = group ?? ServerConfigTests.AdminGroup.ToString(),
    };

    private static async Task<string?> CodeOf(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("code").GetString();
    }

    [Fact]
    public async Task Without_microsoft_settings_only_the_page_works()
    {
        await using var server = new Server(Empty());
        var page = await server.Http.GetAsync("admin/", Ct);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("script-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        foreach (var file in new[] { "app.js", "app.css", "logo.svg" })
            Assert.Equal(HttpStatusCode.OK, (await server.Http.GetAsync("admin/" + file, Ct)).StatusCode);
        foreach (var call in new[] { "info", "connections" })
            Assert.Equal("not_configured", await CodeOf(await server.Http.GetAsync("api/v1/" + call, Ct)));
    }

    [Fact]
    public async Task Without_a_settings_file_there_is_no_page()
    {
        await using var server = new Server(ServerConfigTests.Valid());
        foreach (var path in new[] { "admin/", "admin/api/settings" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task Nothing_works_without_a_code_and_a_code_works_once()
    {
        await using var server = new Server(Configured());
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.GetAsync("admin/api/settings", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.PostAsJsonAsync("admin/api/settings", Settings(), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.PostAsJsonAsync("admin/api/groups", new { search = "a" }, Ct)).StatusCode);
        Assert.Equal("code_wrong", await CodeOf(await server.Http.PostAsJsonAsync("admin/api/session", new { code = "nope" }, Ct)));
        await server.OpenAsync();
        Assert.Equal(HttpStatusCode.OK, (await server.Http.GetAsync("admin/api/settings", Ct)).StatusCode);
        Assert.Equal("code_wrong", await CodeOf(await server.Http.PostAsJsonAsync("admin/api/session", new { code = Code }, Ct)));
        Assert.Empty(server.Microsoft.Asked);

        await server.Http.DeleteAsync("admin/api/session", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Http.GetAsync("admin/api/settings", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_request_from_another_site_is_refused()
    {
        await using var server = new Server(Configured());
        await server.OpenAsync();
        server.Http.DefaultRequestHeaders.Remove(AdminEndpoints.RequestHeader);
        Assert.Equal(HttpStatusCode.BadRequest, (await server.Http.PostAsJsonAsync("admin/api/settings", Settings(), Ct)).StatusCode);
        Assert.False(System.IO.File.Exists(File));
    }

    [Fact]
    public async Task The_secret_is_never_sent_back()
    {
        await using var server = new Server(Configured());
        await server.OpenAsync();
        var text = await server.Http.GetStringAsync("admin/api/settings", Ct);
        Assert.DoesNotContain("s3cret", text);
        Assert.Contains("\"hasSecret\":true", text);
    }

    [Fact]
    public async Task Good_settings_are_tested_saved_and_used_after_a_restart()
    {
        await using var server = new Server(Empty());
        await server.OpenAsync();
        var response = await server.Http.PostAsJsonAsync("admin/api/settings", Settings(), Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(server.Stopping.WaitHandle.WaitOne(5000));
        Assert.True(server.Restart.Take());
        Assert.False(server.Restart.Take());

        var saved = ServerConfig.Load(new ConfigurationBuilder().AddInMemoryCollection(Empty()).AddJsonFile(File).Build());
        Assert.False(saved.NeedsSetup);
        Assert.Equal(("Acme", ServerConfigTests.Tenant, ServerConfigTests.Client, Secret, (Guid?)ServerConfigTests.AdminGroup),
            (saved.Name, saved.TenantId, saved.ClientId, saved.ClientSecret, saved.AdminGroupId));
        Assert.Equal([File], Directory.GetFiles(_folder.FullName));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File));
    }

    [Fact]
    public async Task An_empty_secret_keeps_the_saved_one()
    {
        await using var server = new Server(Configured());
        await server.OpenAsync();
        await server.Http.PostAsJsonAsync("admin/api/settings", Settings(secret: ""), Ct);
        Assert.Equal("s3cret-app", Assert.Single(server.Microsoft.Tried).ClientSecret);
        Assert.Contains("s3cret-app", await System.IO.File.ReadAllTextAsync(File, Ct));
    }

    [Theory]
    [InlineData("tenant", "tenant_unknown")]
    [InlineData("path", "tenant_invalid")]
    [InlineData("group", "group_unknown")]
    [InlineData("team", "group_not_security")]
    [InlineData("name", "name_invalid")]
    [InlineData("secret", "secret_missing")]
    [InlineData("sign-in", "sign_in_failed")]
    [InlineData("roles", "permission_missing")]
    public async Task Wrong_settings_are_named_and_not_saved(string what, string code)
    {
        await using var server = new Server(Empty());
        await server.OpenAsync();
        server.Microsoft.RefuseSignIn = what == "sign-in";
        if (what == "roles") server.Microsoft.Roles = """["User.ReadBasic.All"]""";
        var response = await server.Http.PostAsJsonAsync("admin/api/settings", what switch
        {
            "tenant" => Settings(tenant: "unknown.example"),
            "path" => Settings(tenant: "contoso.example/../x"),
            "group" => Settings(group: Guid.NewGuid().ToString()),
            "team" => Settings(group: Microsoft.Team.ToString()),
            "name" => Settings(name: " "),
            "secret" => Settings(secret: null),
            _ => Settings(),
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await CodeOf(response));
        Assert.False(System.IO.File.Exists(File));
        Assert.False(server.Restart.Take());
    }

    [Fact]
    public async Task Groups_are_found_by_name()
    {
        await using var server = new Server(Configured());
        await server.OpenAsync();
        var response = await server.Http.PostAsJsonAsync("admin/api/groups",
            new { tenant = ServerConfigTests.Tenant, clientId = ServerConfigTests.Client, search = "O'Brien&$x" }, Ct);
        var found = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(ServerConfigTests.AdminGroup.ToString(), found);
        Assert.DoesNotContain(Microsoft.Team.ToString(), found);
        Assert.Contains(Uri.EscapeDataString("securityEnabled eq true and startswith(displayName,'O''Brien&$x')"), new Uri(Assert.Single(server.Microsoft.Asked)).AbsoluteUri);
    }

    [Fact]
    public void A_session_ends_after_an_hour()
    {
        var clock = new Clock();
        var sessions = new AdminSessions(clock);
        var token = sessions.Start();
        Assert.True(sessions.IsValid(token));
        Assert.False(sessions.IsValid(null));
        var other = sessions.Start();
        Assert.False(sessions.IsValid(token));   // a new code closes the old page
        clock.Now += AdminSessions.Lifetime;
        Assert.False(sessions.IsValid(other));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public sealed class SetupCodeTests(Database db) : IClassFixture<Database>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_the_last_code_works_once_and_in_time()
    {
        await db.ResetAsync();
        var codes = new SetupCodes(db.Source);
        var old = await codes.CreateAsync(Ct);
        var code = await codes.CreateAsync(Ct);
        Assert.Matches("^([A-Z0-9]{5}-){3}[A-Z0-9]{5}$", code);
        Assert.False(await codes.RedeemAsync(old, Ct));
        Assert.True(await codes.RedeemAsync($" {code.ToLowerInvariant().Replace("-", " ")}", Ct));
        Assert.False(await codes.RedeemAsync(code, Ct));

        var late = await codes.CreateAsync(Ct);
        await using var command = db.Source.CreateCommand("update setup_code set expires_at = now()");
        await command.ExecuteNonQueryAsync(Ct);
        Assert.False(await codes.RedeemAsync(late, Ct));
    }
}
