using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Conduit.App.Remote;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Sharing;

namespace Conduit.App.Tests;

public class ServerClientTests
{
    private static readonly Uri Address = new(FakeServer.Url);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(string Uri, string? Authorization, string? IfNoneMatch)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Headers.IfNoneMatch.ToString()));
            return answer(request, ct);
        }
    }

    private static (ServerClient Client, Handler Handler) Answering(HttpStatusCode status, byte[] body, string? etag = null, int max = 100_000)
    {
        var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(body) };
            if (etag is not null) response.Headers.TryAddWithoutValidation("ETag", etag);
            return Task.FromResult(response);
        });
        return (new ServerClient(handler, TimeSpan.FromSeconds(5), max), handler);
    }

    private static async Task<ServerError> ErrorOf(Func<Task> action) => (await Assert.ThrowsAsync<ServerException>(action)).Error;

    private static byte[] Tree() =>
        RemoteJson.Serialize(RemoteConnections.FromDocument(MasterExport.CreateShareable(TestDocs.Sample(), new ExportOptions())));

    [Fact]
    public async Task Info_is_asked_without_a_token()
    {
        var (client, handler) = Answering(HttpStatusCode.OK, RemoteJson.Serialize(FakeServer.Info()));
        Assert.Equal("Acme Conduit", (await client.GetInfoAsync(new Uri("https://conduit.example.com/base/"), Ct)).Name);
        Assert.Equal(("https://conduit.example.com/base/api/v1/info", (string?)null), (handler.Requests[0].Uri, handler.Requests[0].Authorization));
    }

    [Fact]
    public async Task Connections_carry_the_token_and_the_etag()
    {
        var (client, handler) = Answering(HttpStatusCode.OK, Tree(), "W/\"abc\"");
        var tree = await client.GetConnectionsAsync(Address, "tok", "\"old\"", Ct);
        Assert.Equal("W/\"abc\"", tree!.ETag);
        Assert.Equal("srv01", tree.Connections.Root.Folders[0].Hosts[0].Name);
        Assert.Equal(("https://conduit.example.com/api/v1/connections", "Bearer tok", "\"old\""), handler.Requests[0]);
    }

    [Fact]
    public async Task Not_modified_is_only_an_answer_to_an_etag()
    {
        var (client, _) = Answering(HttpStatusCode.NotModified, []);
        Assert.Null(await client.GetConnectionsAsync(Address, "tok", "\"1\"", Ct));
        Assert.Equal(ServerError.InvalidResponse, await ErrorOf(() => client.GetConnectionsAsync(Address, "tok", null, Ct)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", ServerError.SignInNeeded)]
    [InlineData(HttpStatusCode.Forbidden, """{"code":"no_access"}""", ServerError.NoAccess)]
    [InlineData(HttpStatusCode.Forbidden, "<html>blocked by a proxy</html>", ServerError.InvalidResponse)]
    [InlineData(HttpStatusCode.Forbidden, """["no_access"]""", ServerError.InvalidResponse)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"code":"groups_unavailable"}""", ServerError.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, "", ServerError.Unavailable)]
    [InlineData(HttpStatusCode.Redirect, "", ServerError.InvalidResponse)]
    [InlineData(HttpStatusCode.OK, "<html>", ServerError.InvalidResponse)]
    [InlineData(HttpStatusCode.OK, """{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","accounts":[null]}""", ServerError.InvalidResponse)]
    public async Task Failures_are_typed(HttpStatusCode status, string body, ServerError expected)
    {
        var (client, _) = Answering(status, Encoding.UTF8.GetBytes(body));
        Assert.Equal(expected, await ErrorOf(() => client.GetConnectionsAsync(Address, "tok", null, Ct)));
    }

    [Fact]
    public async Task Too_large_an_answer_is_refused()
    {
        var (client, _) = Answering(HttpStatusCode.OK, Tree(), max: 100);
        Assert.Equal(ServerError.InvalidResponse, await ErrorOf(() => client.GetConnectionsAsync(Address, "tok", null, Ct)));
    }

    [Fact]
    public async Task Network_errors_and_timeouts_are_unreachable()
    {
        var broken = new ServerClient(new Handler((_, _) => throw new HttpRequestException("no route")), TimeSpan.FromSeconds(5));
        Assert.Equal(ServerError.Unreachable, await ErrorOf(() => broken.GetInfoAsync(Address, Ct)));

        var tls = new ServerClient(new Handler((_, _) => throw new HttpRequestException(HttpRequestError.SecureConnectionError)), TimeSpan.FromSeconds(5));
        Assert.Equal(ServerError.Untrusted, await ErrorOf(() => tls.GetInfoAsync(Address, Ct)));

        var slow = new ServerClient(new Handler(async (_, ct) => { await Task.Delay(-1, ct); return new(); }), TimeSpan.FromMilliseconds(50));
        Assert.Equal(ServerError.Unreachable, await ErrorOf(() => slow.GetInfoAsync(Address, Ct)));

        using var cts = new CancellationTokenSource(50);
        var waiting = new ServerClient(new Handler(async (_, ct) => { await Task.Delay(-1, ct); return new(); }), TimeSpan.FromMinutes(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.GetInfoAsync(Address, cts.Token));
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        // The real handler against a local listener: the token must not travel to the other address.
        using var listener = new HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var asked = new List<string>();
        var serving = Task.Run(async () =>
        {
            while (true)
            {
                var context = await listener.GetContextAsync();
                lock (asked) asked.Add(context.Request.Url!.AbsolutePath);
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = $"http://localhost:{port}/elsewhere";
                context.Response.Close();
            }
        }, TestContext.Current.CancellationToken);

        using var client = new ServerClient();
        Assert.Equal(ServerError.InvalidResponse,
            await ErrorOf(() => client.GetConnectionsAsync(new Uri($"http://localhost:{port}/"), "tok", null, Ct)));
        Assert.Equal(["/api/v1/connections"], asked);
        listener.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => serving);
    }

    private static int FreePort()
    {
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Another_identity_is_refused_before_signing_in()
    {
        var server = new FakeServer();
        var link = ServerSync.CreateLink(Address, server.CurrentInfo);
        server.CurrentInfo = FakeServer.Info(tenant: "33333333-3333-4333-8333-333333333333");
        server.Approved.Add(Address);
        var reader = server.For(Path.GetTempPath(), TimeProvider.System).Reader;
        foreach (var mode in Enum.GetValues<SignInMode>())
            Assert.Equal(ServerError.NotSameServer, await ErrorOf(() => reader.ReadAsync(link, null, mode, Ct)));
        Assert.Equal((0, 0, 0), (server.SilentSignIns, server.SignIns.Count, server.Reads));
    }

    [Fact]
    public async Task Another_user_gets_the_whole_list()
    {
        var server = new FakeServer();
        var link = ServerSync.CreateLink(Address, server.CurrentInfo);
        link.Account = "jan@example.com";
        link.ETag = server.ETag;
        server.Approved.Add(Address);
        var result = await server.For(Path.GetTempPath(), TimeProvider.System).Reader.ReadAsync(link, server.Master.DocumentId, SignInMode.Silent, Ct);
        Assert.NotNull(result.Tree);
        Assert.Null(server.LastETag);
    }

    [Theory]
    [InlineData("https://conduit.example.com:8443/base/", "conduit.example.com.cdx")]
    [InlineData("http://[::1]:5080/", "__1.cdx")]
    public void File_name_follows_the_host(string address, string expected) =>
        Assert.EndsWith(expected, LinkedFiles.PathFor("folder", new Uri(address)));
}
