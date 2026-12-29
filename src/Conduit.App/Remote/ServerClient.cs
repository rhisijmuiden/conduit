using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Conduit.Core.Remote;

namespace Conduit.App.Remote;

/// <summary>
/// Server API over HTTPS. Never follows a redirect (the token would travel along), stops at a size limit and a timeout,
/// and keeps no log.
/// </summary>
public sealed class ServerClient : IServerClient, IDisposable
{
    public const int MaxTreeBytes = 32 * 1024 * 1024;
    private const int MaxSmallBytes = 64 * 1024;
    private const int MaxETagLength = 200;

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly int _maxTreeBytes;

    public ServerClient()
        : this(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),   // follows DNS changes
        }, TimeSpan.FromSeconds(30))
    {
    }

    /// <summary>For tests: any handler, timeout and size limit.</summary>
    internal ServerClient(HttpMessageHandler handler, TimeSpan timeout, int maxTreeBytes = MaxTreeBytes)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };   // GetAsync has its own, including the body
        _timeout = timeout;
        _maxTreeBytes = maxTreeBytes;
    }

    public void Dispose() => _http.Dispose();

    public async Task<ServerInfo> GetInfoAsync(Uri address, CancellationToken ct)
    {
        var answer = await GetAsync(address, "api/v1/info", null, null, MaxSmallBytes, ct).ConfigureAwait(false);
        if (answer.Status != HttpStatusCode.OK) throw Unexpected(answer.Status);
        return Parse(() => RemoteJson.DeserializeInfo(answer.Body));
    }

    public async Task<ServerTree?> GetConnectionsAsync(Uri address, string accessToken, string? etag, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var answer = await GetAsync(address, "api/v1/connections", accessToken, etag, _maxTreeBytes, ct).ConfigureAwait(false);
        switch (answer.Status)
        {
            case HttpStatusCode.OK:
                return new ServerTree(Parse(() => ReadTree(answer.Body)), answer.ETag);
            case HttpStatusCode.NotModified when etag is not null:
                return null;
            case HttpStatusCode.Unauthorized:
                throw new ServerException(ServerError.SignInNeeded);
            // Only the server itself says no_access. A 403 of a proxy in between must not empty the colleague's list.
            case HttpStatusCode.Forbidden when ProblemCode(answer.Body) == "no_access":
                throw new ServerException(ServerError.NoAccess);
            default:
                throw Unexpected(answer.Status);
        }
    }

    private static RemoteConnections ReadTree(byte[] json)
    {
        var tree = RemoteJson.DeserializeConnections(json);
        foreach (var account in tree.Accounts)
        {
            if (account is null) throw new InvalidDataException("Empty account.");
            account.Name ??= string.Empty;
        }
        return tree;
    }

    /// <summary>The answer is untrusted input: whatever goes wrong while reading it means that it cannot be used.</summary>
    private static T Parse<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ServerException(ServerError.InvalidResponse);
        }
    }

    private static ServerException Unexpected(HttpStatusCode status) => new(
        (int)status >= 500 || status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
            ? ServerError.Unavailable
            : ServerError.InvalidResponse);

    private static string? ProblemCode(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                   && json.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Answer(HttpStatusCode Status, byte[] Body, string? ETag);

    private async Task<Answer> GetAsync(Uri address, string path, string? token, string? etag, int maxBytes, CancellationToken ct)
    {
        if (address.Scheme != Uri.UriSchemeHttps && !address.IsLoopback) throw new ServerException(ServerError.InvalidResponse);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, path));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (EntityTagHeaderValue.TryParse(etag, out var known)) request.Headers.IfNoneMatch.Add(known);

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            var tag = response.Headers.ETag?.ToString();
            var body = response.StatusCode switch
            {
                HttpStatusCode.OK => await ReadAsync(response.Content, maxBytes, limit.Token).ConfigureAwait(false),
                HttpStatusCode.Forbidden => await ReadAsync(response.Content, MaxSmallBytes, limit.Token).ConfigureAwait(false),
                _ => [],
            };
            return new Answer(response.StatusCode, body, tag is { Length: <= MaxETagLength } ? tag : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ServerException(ServerError.Unreachable);
        }
        catch (HttpRequestException ex)
        {
            throw new ServerException(ex.HttpRequestError == HttpRequestError.SecureConnectionError ? ServerError.Untrusted : ServerError.Unreachable);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)   // connection lost, or broken compression
        {
            throw new ServerException(ServerError.Unreachable);
        }
    }

    /// <summary>Counts what comes out of the decompression, so a small answer cannot grow into a huge one.</summary>
    private static async Task<byte[]> ReadAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new ServerException(ServerError.InvalidResponse);
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
