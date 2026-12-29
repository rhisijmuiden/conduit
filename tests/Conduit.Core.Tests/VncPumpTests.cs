using Conduit.Core.Vnc;

namespace Conduit.Core.Tests;

public class VncPumpTests
{
    /// <summary>Endless source of blocks of 10 bytes that counts how often it was read.</summary>
    private sealed class Source(int blocks = int.MaxValue)
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
        {
            if (Reads >= blocks)
            {
                return ValueTask.FromResult(0);
            }
            buffer.Span[..10].Fill((byte)Interlocked.Increment(ref _reads));
            return ValueTask.FromResult(10);
        }

        public async Task WaitForReadsAsync(int count)
        {
            var deadline = DateTime.UtcNow + VncTest.Timeout;
            while (Reads < count && DateTime.UtcNow < deadline)
            {
                await Task.Delay(5, VncTest.Ct);
            }
            await Task.Delay(50, VncTest.Ct); // Time to read too much.
            Assert.Equal(count, Reads);
        }
    }

    [Fact]
    public async Task Delivers_everything_in_order_until_the_end()
    {
        var delivered = new List<byte>();
        var pump = new VncPump(async data =>
        {
            await Task.Yield();
            delivered.AddRange(data.ToArray());
        });

        await pump.RunAsync(new Source(blocks: 3).ReadAsync, VncTest.Ct);

        Assert.Equal(Enumerable.Range(1, 3).SelectMany(i => Enumerable.Repeat((byte)i, 10)), delivered);
    }

    [Fact]
    public async Task Pauses_at_the_window_and_ignores_bogus_acknowledgements()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(VncTest.Ct);
        var source = new Source();
        var pump = new VncPump(_ => Task.CompletedTask, window: 30);
        pump.Acknowledge(int.MaxValue); // Nothing outstanding yet: gives no credit.
        var run = pump.RunAsync(source.ReadAsync, cts.Token);

        await source.WaitForReadsAsync(3);
        pump.Acknowledge(0);
        pump.Acknowledge(-100);
        pump.Acknowledge(int.MinValue);
        await source.WaitForReadsAsync(3);
        pump.Acknowledge(10);
        await source.WaitForReadsAsync(4);
        pump.Acknowledge(int.MaxValue); // More than outstanding: one full window, not more.
        await source.WaitForReadsAsync(7);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(VncTest.Timeout, VncTest.Ct));
    }

    [Fact]
    public async Task Acknowledging_during_delivery_counts()
    {
        VncPump? pump = null;
        pump = new VncPump(data =>
        {
            Parallel.For(0, data.Length, _ => pump!.Acknowledge(1));
            return Task.CompletedTask;
        }, window: 10);

        await pump.RunAsync(new Source(blocks: 200).ReadAsync, VncTest.Ct).WaitAsync(VncTest.Timeout, VncTest.Ct);
    }

    [Fact]
    public async Task Cancellation_ends_a_blocked_read_and_a_blocked_delivery()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(VncTest.Ct);
        var reading = new VncPump(_ => Task.CompletedTask).RunAsync(async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                throw new IOException("Closed."); // What a closed socket gives.
            }
            return 0;
        }, cts.Token);
        var delivering = new VncPump(_ => new TaskCompletionSource().Task).RunAsync(new Source().ReadAsync, cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(VncTest.Timeout, VncTest.Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivering.WaitAsync(VncTest.Timeout, VncTest.Ct));
    }

    [Fact]
    public async Task Failures_pass_through() =>
        await Assert.ThrowsAsync<IOException>(() => new VncPump(_ => Task.CompletedTask)
            .RunAsync((_, _) => throw new IOException("Reset."), VncTest.Ct));
}
