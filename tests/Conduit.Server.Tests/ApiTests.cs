using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Server.Access;
using Conduit.Server.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Conduit.Server.Tests;

/// <summary>The API with a local signing key and fake groups and database.</summary>
public class ApiTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test" };
    private static readonly string Issuer = $"https://login.microsoftonline.com/{ServerConfigTests.Tenant}/v2.0";

    private sealed class FakeStore : IConnectionStore
    {
        public StoredConnections? Stored { get; set; }
        public Exception? Failure { get; set; }
        public Task PingAsync(CancellationToken ct) => Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        public Task<StoredConnections?> LoadAsync(CancellationToken ct) =>
            Failure is null ? Task.FromResult(Stored) : Task.FromException<StoredConnections?>(Failure);
    }

    private sealed class FakeGroups : IGroupSource
    {
        public HashSet<Guid> Member { get; } = [];
        public bool Down { get; set; }
        public Guid? AskedFor { get; private set; }

        public Task<IReadOnlySet<Guid>> GetMemberGroupsAsync(Guid userId, IReadOnlySet<Guid> candidates, CancellationToken ct)
        {
            AskedFor = userId;
            return Down
                ? throw new GroupsUnavailableException("down")
                : Task.FromResult<IReadOnlySet<Guid>>(Member.Intersect(candidates).ToHashSet());
        }
    }

    /// <summary>Microsoft does not answer.</summary>
    private sealed class NoAnswer : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel) => throw new IOException("unreachable");
    }

    private sealed class Api : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public Sample Sample { get; } = new();
        public FakeStore Store { get; } = new();
        public FakeGroups Groups { get; } = new();
        public HttpClient Http { get; }

        public Api(bool keys = true)
        {
            Store.Stored = new StoredConnections(Sample.Shared(), [new FolderGrant(Sample.Servers.Id, Group, AccessLevel.Connect)], 1);
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(ServerConfigTests.Valid());
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            _app = ServerApp.Build(builder, services =>
            {
                services.AddSingleton<IConnectionStore>(Store);
                services.AddSingleton<IGroupSource>(Groups);
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
                {
                    if (keys) o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { Key } };
                    else o.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                        "https://login.example.com/", new OpenIdConnectConfigurationRetriever(), new NoAnswer());
                });
            });
            _app.Start();
            Http = _app.GetTestClient();
            Http.BaseAddress = new Uri("https://conduit.example.com/");
        }

        public Task<HttpResponseMessage> GetAsync(string? token, string? etag = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/connections");
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            return Http.SendAsync(request, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await _app.DisposeAsync();
        }
    }

    private static string Token(Action<SecurityTokenDescriptor>? change = null)
    {
        var token = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ServerConfigTests.Client.ToString(),
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["tid"] = ServerConfigTests.Tenant.ToString(), ["oid"] = Guid.NewGuid().ToString(), ["scp"] = "openid access_as_user",
            },
        };
        change?.Invoke(token);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(token);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Info_and_health_need_no_sign_in()
    {
        await using var api = new Api();
        var info = RemoteJson.DeserializeInfo(await api.Http.GetByteArrayAsync("api/v1/info", Ct));
        Assert.Equal(("Acme", 1, ServerConfigTests.Tenant.ToString()), (info.Name, info.ApiVersion, info.TenantId));

        var health = await api.Http.GetAsync("healthz", Ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("nosniff", health.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(health.Headers.Contains("Strict-Transport-Security"));

        api.Store.Failure = new NpgsqlException("s3cret detail");
        var down = await api.Http.GetAsync("healthz", Ct);
        await AssertProblemAsync(down, HttpStatusCode.ServiceUnavailable, "database_unavailable");
        Assert.DoesNotContain("s3cret", await down.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_member_gets_the_filtered_tree()
    {
        await using var api = new Api();
        api.Groups.Member.Add(Group);
        var user = Guid.NewGuid();
        var response = await api.GetAsync(Token(t => t.Claims["oid"] = user.ToString()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(user, api.Groups.AskedFor);
        Assert.Equal("private, no-store", string.Join(", ", response.Headers.GetValues("Cache-Control").SelectMany(v => v.Split(", ")).Order().Reverse()));
        var tree = RemoteJson.DeserializeConnections(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(["app01", "lnx01"], tree.ToMaster().EnumerateHosts().Select(x => x.Host.Name));
        Assert.Equal(api.Sample.Doc.DocumentId, tree.DocumentId);
    }

    [Fact]
    public async Task No_group_or_no_import_is_403_and_the_admin_group_sees_everything()
    {
        await using var api = new Api();
        await AssertProblemAsync(await api.GetAsync(Token()), HttpStatusCode.Forbidden, "no_access");

        api.Groups.Member.Add(ServerConfigTests.AdminGroup);
        var response = await api.GetAsync(Token());
        var tree = RemoteJson.DeserializeConnections(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(4, tree.ToMaster().EnumerateHosts().Count());

        api.Store.Stored = null;
        await AssertProblemAsync(await api.GetAsync(Token()), HttpStatusCode.Forbidden, "no_access");
    }

    [Fact]
    public async Task The_etag_follows_what_the_user_may_see()
    {
        await using var api = new Api();
        api.Groups.Member.Add(Group);
        var etag = (await api.GetAsync(Token())).Headers.ETag!.ToString();

        // Another tree elsewhere raises the revision, but nothing changes for this user.
        api.Sample.Lab.Name = "Lab 2";
        api.Store.Stored = api.Store.Stored! with { Connections = api.Sample.Shared(), Revision = 2 };
        var same = await api.GetAsync(Token(), $"\"other\", W/{etag}");
        Assert.Equal(HttpStatusCode.NotModified, same.StatusCode);
        Assert.Equal(etag, same.Headers.ETag!.ToString());
        Assert.Empty(await same.Content.ReadAsByteArrayAsync(Ct));

        // Other groups, same revision.
        api.Groups.Member.Add(ServerConfigTests.AdminGroup);
        var changed = await api.GetAsync(Token(), etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag!.ToString());

        // Access removed: the old etag does not help.
        api.Groups.Member.Clear();
        await AssertProblemAsync(await api.GetAsync(Token(), etag), HttpStatusCode.Forbidden, "no_access");
    }

    [Fact]
    public async Task Unusable_tokens_are_401()
    {
        await using var api = new Api();
        api.Groups.Member.Add(Group);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(Token())).StatusCode);

        using var otherKey = RSA.Create(2048);
        var tokens = new Dictionary<string, string?>
        {
            ["none"] = null,
            ["garbage"] = "abc",
            ["another key"] = Token(t => t.SigningCredentials = new(new RsaSecurityKey(otherKey) { KeyId = "test" }, SecurityAlgorithms.RsaSha256)),
            ["not signed"] = Token(t => t.SigningCredentials = null),
            ["signed with the public key as password"] = Token(t => t.SigningCredentials =
                new(new SymmetricSecurityKey(Key.Rsa.ExportSubjectPublicKeyInfo()) { KeyId = "test" }, SecurityAlgorithms.HmacSha256)),
            ["another algorithm"] = Token(t => t.SigningCredentials = new(Key, SecurityAlgorithms.RsaSha512)),
            ["another issuer"] = Token(t => t.Issuer = "https://login.microsoftonline.com/other/v2.0"),
            ["another audience"] = Token(t => t.Audience = "https://graph.microsoft.com"),
            ["expired"] = Token(t => t.Expires = DateTime.UtcNow.AddMinutes(-10)),
            ["no end"] = Token(t => t.Expires = null),
            ["another tenant"] = Token(t => t.Claims["tid"] = Guid.NewGuid().ToString()),
            ["no tenant"] = Token(t => t.Claims.Remove("tid")),
            ["app-only"] = Token(t => { t.Claims.Remove("scp"); t.Claims["roles"] = "access_as_user"; }),
            ["another scope"] = Token(t => t.Claims["scp"] = "access_as_user2 openid"),
            ["no user"] = Token(t => t.Claims.Remove("oid")),
        };
        foreach (var (name, token) in tokens)
        {
            var response = await api.GetAsync(token);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{name}: {response.StatusCode}");
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().ToString());   // no reason
        }
    }

    [Fact]
    public async Task What_cannot_be_checked_is_503()
    {
        await using var api = new Api();
        api.Groups.Member.Add(Group);
        api.Groups.Down = true;
        await AssertProblemAsync(await api.GetAsync(Token()), HttpStatusCode.ServiceUnavailable, "groups_unavailable");

        api.Store.Failure = new NpgsqlException("down");
        await AssertProblemAsync(await api.GetAsync(Token()), HttpStatusCode.ServiceUnavailable, "database_unavailable");

        await using var noKeys = new Api(keys: false);
        await AssertProblemAsync(await noKeys.GetAsync(Token()), HttpStatusCode.ServiceUnavailable, "groups_unavailable");
        Assert.Equal(HttpStatusCode.Unauthorized, (await noKeys.GetAsync(null)).StatusCode);
    }

    [Fact]
    public async Task Requests_are_limited_per_user()
    {
        await using var api = new Api();
        api.Groups.Member.Add(Group);
        var busy = Token();
        for (var i = 0; i < ServerApp.RequestsPerMinutePerUser; i++)
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(busy)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await api.GetAsync(busy)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(Token())).StatusCode);
    }

    [Fact]
    public async Task Requests_are_limited_per_address()
    {
        await using var api = new Api();
        for (var i = 0; i < ServerApp.RequestsPerMinutePerAddress; i++)
            Assert.Equal(HttpStatusCode.OK, (await api.Http.GetAsync("api/v1/info", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await api.Http.GetAsync("api/v1/info", Ct)).StatusCode);
    }
}
