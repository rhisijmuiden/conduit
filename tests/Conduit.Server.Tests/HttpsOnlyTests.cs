using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Conduit.Server.Tests;

public class HttpsOnlyTests
{
    [Theory]
    [InlineData("http", "192.0.2.7", "/api/v1/connections", 400)]
    [InlineData("https", "192.0.2.7", "/api/v1/connections", 200)]
    [InlineData("http", "127.0.0.1", "/api/v1/connections", 200)]
    [InlineData("http", "192.0.2.7", "/healthz", 200)]
    public async Task Behind_a_proxy_plain_http_from_elsewhere_is_refused(string scheme, string from, string path, int status)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = scheme;
        http.Request.Path = path;
        http.Connection.RemoteIpAddress = IPAddress.Parse(from);
        await ServerApp.RefuseUnencrypted(http, _ => Task.CompletedTask);
        Assert.Equal(status, http.Response.StatusCode);
    }
}
