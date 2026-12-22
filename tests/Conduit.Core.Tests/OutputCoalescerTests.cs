using System.Collections.Concurrent;
using Conduit.Core.Sessions;

namespace Conduit.Core.Tests;

public sealed class OutputCoalescerTests
{
    /// <summary>A "UI thread" that only runs posted work when the test says so.</summary>
    private sealed class ManualDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        public int Posted;
        public void Post(Action a) { Interlocked.Increment(ref Posted); _queue.Enqueue(a); }
        public void RunAll() { while (_queue.TryDequeue(out var a)) a(); }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Bytes(int n, byte value) => Enumerable.Repeat(value, n).ToArray();

    [Fact]
    public void Idle_terminal_delivers_the_first_chunk_right_away()
    {
        var ui = new ManualDispatcher();
        var received = new List<byte[]>();
        using var c = new OutputCoalescer(ui.Post, d => received.Add(d.ToArray()), TimeSpan.Zero);

        Assert.True(c.AppendAsync("hi"u8, Ct).IsCompletedSuccessfully);
        Assert.Equal(1, ui.Posted);
        ui.RunAll();
        Assert.Equal(["hi"u8.ToArray()], received);
    }

    [Fact]
    public void Chunks_that_arrive_while_a_delivery_is_pending_are_merged_in_order()
    {
        var ui = new ManualDispatcher();
        var received = new List<byte[]>();
        using var c = new OutputCoalescer(ui.Post, d => received.Add(d.ToArray()), TimeSpan.Zero);

        var expected = new List<byte>();
        for (var i = 0; i < 100; i++)
        {
            var chunk = Bytes(1000, (byte)i);
            expected.AddRange(chunk);
            _ = c.AppendAsync(chunk, Ct);
        }
        Assert.Equal(1, ui.Posted);
        ui.RunAll();

        Assert.Single(received);
        Assert.Equal(expected, received[0]);
        Assert.Equal(1, c.Deliveries);

        // Next burst gets a new delivery.
        _ = c.AppendAsync("x"u8, Ct);
        ui.RunAll();
        Assert.Equal(2, received.Count);
    }

    [Fact]
    public async Task Backpressure_waits_until_the_pending_bytes_are_delivered()
    {
        var ui = new ManualDispatcher();
        var total = 0;
        using var c = new OutputCoalescer(ui.Post, d => total += d.Length, TimeSpan.Zero, maxPending: 1000);

        Assert.True(c.AppendAsync(Bytes(600, 1), Ct).IsCompleted);
        var blocked = c.AppendAsync(Bytes(600, 2), Ct);
        Assert.False(blocked.IsCompleted);

        ui.RunAll();
        Assert.Equal(1200, total);
        await blocked.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Deliveries_are_spaced_by_the_minimum_interval()
    {
        var posted = new SemaphoreSlim(0);
        var received = 0;
        void Post(Action a) { a(); posted.Release(); }
        using var c = new OutputCoalescer(Post, d => received += d.Length, TimeSpan.FromMilliseconds(150));

        await c.AppendAsync("a"u8, Ct);                  // idle: immediate
        Assert.True(posted.Wait(0, Ct));
        Assert.Equal(1, received);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await c.AppendAsync("b"u8, Ct);                  // right after a delivery: waits for the timer
        Assert.False(posted.Wait(0, Ct));
        Assert.True(await posted.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.True(sw.ElapsedMilliseconds >= 100, $"delivered after {sw.ElapsedMilliseconds} ms");
        Assert.Equal(2, received);
    }

    [Fact]
    public async Task FlushSoon_skips_the_interval_so_later_work_sees_all_output()
    {
        var ui = new ManualDispatcher();
        var log = new List<string>();
        using var c = new OutputCoalescer(ui.Post, d => log.Add(System.Text.Encoding.ASCII.GetString(d)), TimeSpan.FromSeconds(30));

        await c.AppendAsync("first"u8, Ct);
        ui.RunAll();
        await c.AppendAsync("last"u8, Ct);          // waits for the 30 s interval
        Assert.Equal(1, ui.Posted);

        c.FlushSoon();
        ui.Post(() => log.Add("ended"));
        ui.RunAll();
        Assert.Equal(["first", "last", "ended"], log);
    }

    [Fact]
    public async Task A_full_batch_does_not_wait_for_the_interval()
    {
        var ui = new ManualDispatcher();
        var total = 0;
        using var c = new OutputCoalescer(ui.Post, d => total += d.Length, TimeSpan.FromSeconds(30), maxPending: 1000);

        await c.AppendAsync("a"u8, Ct);
        ui.RunAll();                                     // starts the 30 s interval
        _ = c.AppendAsync(Bytes(500, 1), Ct);
        Assert.Equal(1, ui.Posted);                      // waiting for the interval
        var blocked = c.AppendAsync(Bytes(600, 2), Ct);  // batch full: posted now
        Assert.Equal(2, ui.Posted);
        ui.RunAll();
        await blocked.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1101, total);
    }

    [Fact]
    public async Task Dispose_releases_a_waiting_reader_and_drops_output()
    {
        var ui = new ManualDispatcher();
        var total = 0;
        var c = new OutputCoalescer(ui.Post, d => total += d.Length, TimeSpan.Zero, maxPending: 10);
        var blocked = c.AppendAsync(Bytes(20, 1), Ct);
        Assert.False(blocked.IsCompleted);

        c.Dispose();
        await blocked.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        ui.RunAll();
        Assert.Equal(0, total);
        Assert.True(c.AppendAsync("x"u8, Ct).IsCompleted);
    }

    [Fact]
    public async Task Cancellation_stops_waiting()
    {
        var ui = new ManualDispatcher();
        using var c = new OutputCoalescer(ui.Post, _ => { }, TimeSpan.Zero, maxPending: 10);
        using var cts = new CancellationTokenSource();
        var blocked = c.AppendAsync(Bytes(20, 1), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);
    }
}
