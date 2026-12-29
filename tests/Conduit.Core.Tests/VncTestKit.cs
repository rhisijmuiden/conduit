using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Conduit.Core.Vnc;

namespace Conduit.Core.Tests;

/// <summary>Records what the handshake asks, in order, and gives fixed answers.</summary>
internal sealed class VncTestCallbacks : IVncHandshakeCallbacks
{
    public List<string> Calls { get; } = [];
    public VncCredentials? Credentials { get; init; } = new("user", "secret");
    public bool TrustServer { get; init; } = true;
    public bool AcceptExposedLogin { get; init; } = true;
    public bool AcceptNoIdentity { get; init; } = true;
    public VncServerIdentity? Identity { get; private set; }

    public Task<VncCredentials?> GetCredentialsAsync(VncCredentialRequest request, CancellationToken ct)
    {
        Calls.Add(request.NeedsUsername ? "login" : "password");
        return Task.FromResult(Credentials);
    }

    public Task<bool> VerifyServerAsync(VncServerIdentity identity, CancellationToken ct)
    {
        Calls.Add("verify");
        Identity = identity;
        return Task.FromResult(TrustServer);
    }

    public Task RememberServerAsync(VncServerIdentity identity, CancellationToken ct)
    {
        Calls.Add("remember");
        Identity = identity;
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmExposedLoginAsync(CancellationToken ct)
    {
        Calls.Add("exposed");
        return Task.FromResult(AcceptExposedLogin);
    }

    public Task<bool> ConfirmNoIdentityAsync(CancellationToken ct)
    {
        Calls.Add("no-identity");
        return Task.FromResult(AcceptNoIdentity);
    }
}

/// <summary>One scripted VNC server connection over loopback TCP.</summary>
internal sealed class VncFakeServer : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly TcpClient _server;

    private VncFakeServer(TcpClient client, TcpClient server, Func<Stream, Task> script)
    {
        _client = client;
        _server = server;
        Client = client.GetStream();
        Script = Task.Run(async () =>
        {
            await script(server.GetStream());
        });
    }

    public Stream Client { get; }

    /// <summary>Await it to see failed asserts of the server side.</summary>
    public Task Script { get; }

    public static async Task<VncFakeServer> StartAsync(Func<Stream, Task> script)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, VncTest.Ct);
        return new VncFakeServer(client, await listener.AcceptTcpClientAsync(VncTest.Ct), script);
    }

    public Task<VncConnection> OpenAsync(IVncHandshakeCallbacks callbacks, CancellationToken? ct = null) =>
        VncConnection.OpenAsync(Client, "localhost", callbacks, ct ?? VncTest.Ct).WaitAsync(VncTest.Timeout, VncTest.Ct);

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _server.Dispose();
        return ValueTask.CompletedTask;
    }
}

internal static class VncTest
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static byte[] U32(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
        }
        return bytes;
    }

    public static byte[] Text(string text) => [.. U32((uint)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    public static Task SendAsync(this Stream stream, params byte[] bytes) => stream.WriteAsync(bytes, Ct).AsTask();

    public static async Task<byte[]> ReceiveAsync(this Stream stream, int count)
    {
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes, Ct).AsTask().WaitAsync(Timeout, Ct);
        return bytes;
    }

    public static async Task ExpectAsync(this Stream stream, params byte[] expected) =>
        Assert.Equal(expected, await stream.ReceiveAsync(expected.Length));

    /// <summary>The client hung up without sending anything else.</summary>
    public static async Task ExpectClosedAsync(this Stream stream)
    {
        try
        {
            Assert.Equal(0, await stream.ReadAsync(new byte[1], Ct).AsTask().WaitAsync(Timeout, Ct));
        }
        catch (IOException)
        {
            // A reset is closed as well.
        }
    }

    /// <summary>Version exchange and type list of a 3.7+ server, up to the client's choice.</summary>
    public static async Task OfferAsync(this Stream stream, byte[] types, int expectedChoice, string version = "003.008")
    {
        await stream.SendAsync(Encoding.ASCII.GetBytes($"RFB {version}\n"));
        await stream.ReceiveAsync(12);
        await stream.SendAsync([(byte)types.Length, .. types]);
        await stream.ExpectAsync((byte)expectedChoice);
    }

    /// <summary>VeNCrypt 0.2 up to the client's choice of subtype.</summary>
    public static async Task OfferVeNCryptAsync(this Stream stream, uint[] subtypes, uint expectedChoice)
    {
        await stream.OfferAsync([19], 19);
        await stream.SendAsync(0, 2);
        await stream.ExpectAsync(0, 2);
        await stream.SendAsync([0, (byte)subtypes.Length, .. U32(subtypes)]);
        await stream.ExpectAsync(U32(expectedChoice));
    }

    public static async Task<byte[]> ReadPageAsync(this VncConnection connection, int count)
    {
        var bytes = new byte[count];
        var done = 0;
        while (done < count)
        {
            var read = await connection.ReadAsync(bytes.AsMemory(done), Ct).AsTask().WaitAsync(Timeout, Ct);
            Assert.True(read > 0, "The connection ended early.");
            done += read;
        }
        return bytes;
    }

    public static Task WritePageAsync(this VncConnection connection, params byte[] bytes) =>
        connection.WriteAsync(bytes, Ct).AsTask().WaitAsync(Timeout, Ct);

    /// <summary>Plays noVNC up to and including the ClientInit byte.</summary>
    public static async Task PlayPageAsync(this VncConnection connection)
    {
        Assert.Equal("RFB 003.008\n"u8.ToArray(), await connection.ReadPageAsync(12));
        await connection.WritePageAsync("RFB 003.008\n"u8.ToArray());
        Assert.Equal([1, 1], await connection.ReadPageAsync(2));
        await connection.WritePageAsync(1);
        Assert.Equal(new byte[4], await connection.ReadPageAsync(4));
        await connection.WritePageAsync(1);
    }
}
