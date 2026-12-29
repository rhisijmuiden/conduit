using Conduit.Core.Vnc;

namespace Conduit.Core.Tests;

public class VncConnectionTests
{
    /// <summary>Server without authentication that goes on with <paramref name="session"/>.</summary>
    private static Task<VncFakeServer> StartAsync(Func<Stream, Task> session) => VncFakeServer.StartAsync(async s =>
    {
        await s.OfferAsync([1], 1);
        await s.SendAsync(VncTest.U32(0));
        await session(s);
    });

    [Fact]
    public async Task Page_sees_a_38_server_without_authentication()
    {
        await using var server = await StartAsync(async s =>
        {
            await s.ExpectAsync(1);
            await s.SendAsync(10, 11, 12);
            s.Close();
        });
        await using var connection = await server.OpenAsync(new VncTestCallbacks());

        await connection.PlayPageAsync();

        Assert.Equal([10, 11, 12], await connection.ReadPageAsync(3));
        Assert.Equal(0, await connection.ReadAsync(new byte[10], VncTest.Ct));
        await server.Script;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(13)]
    [InlineData(100)]
    public async Task Page_bytes_survive_any_chunking(int chunk)
    {
        await using var server = await StartAsync(s => s.ExpectAsync(1, 2, 3, 4));
        await using var connection = await server.OpenAsync(new VncTestCallbacks());

        foreach (var part in new byte[][] { [.. "RFB 003.008\n"u8, 1, 1, 2, 3, 4] }.SelectMany(all => all.Chunk(chunk)))
        {
            await connection.WritePageAsync(part);
        }

        await server.Script.WaitAsync(VncTest.Timeout, VncTest.Ct);
        var one = new byte[1]; // A tiny buffer on the reading side as well.
        var received = new List<byte>();
        while (received.Count < 18)
        {
            Assert.Equal(1, await connection.ReadAsync(one, VncTest.Ct));
            received.Add(one[0]);
        }
        Assert.Equal([.. "RFB 003.008\n"u8, 1, 1, 0, 0, 0, 0], received);
    }

    [Fact]
    public async Task Reading_waits_for_the_page()
    {
        await using var server = await StartAsync(_ => Task.CompletedTask);
        await using var connection = await server.OpenAsync(new VncTestCallbacks());
        await connection.ReadPageAsync(12);

        var read = connection.ReadPageAsync(2);
        await connection.WritePageAsync("RFB 003"u8.ToArray());
        await Task.Delay(50, VncTest.Ct);
        Assert.False(read.IsCompleted);

        await connection.WritePageAsync(".008\n"u8.ToArray());
        Assert.Equal([1, 1], await read);
    }

    [Theory]
    [InlineData("RFB 003.003\n", 1)]
    [InlineData("RFB 003.008\n", 2)]
    public async Task Wrong_page_answer_is_a_protocol_error(string version, byte type)
    {
        await using var server = await StartAsync(s => s.ExpectClosedAsync());
        await using var connection = await server.OpenAsync(new VncTestCallbacks());
        await connection.ReadPageAsync(12);
        var read = type == 1 ? connection.ReadPageAsync(2) : connection.ReadPageAsync(3);

        var write = await Assert.ThrowsAsync<VncException>(
            () => connection.WritePageAsync([.. System.Text.Encoding.ASCII.GetBytes(version), type]));

        Assert.Equal(VncError.Protocol, write.Error);
        await Assert.ThrowsAsync<VncException>(() => read); // The reader does not keep waiting.
        await connection.DisposeAsync();
        await server.Script;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_reader_ends_on_cancel_and_dispose(bool dispose)
    {
        await using var server = await StartAsync(_ => Task.CompletedTask);
        var connection = await server.OpenAsync(new VncTestCallbacks());
        await connection.ReadPageAsync(12);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(VncTest.Ct);
        var read = connection.ReadAsync(new byte[1], cts.Token).AsTask();

        if (dispose)
        {
            await connection.DisposeAsync();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => read.WaitAsync(VncTest.Timeout, VncTest.Ct));
        }
        else
        {
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(VncTest.Timeout, VncTest.Ct));
        }
        await connection.DisposeAsync(); // Twice is fine.
    }
}
