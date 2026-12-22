using System.Buffers;
using System.Diagnostics;

namespace Conduit.Core.Sessions;

/// <summary>Receives a batch of output on the consumer (UI) thread. The span is only valid during the call.</summary>
public delegate void OutputSink(ReadOnlySpan<byte> data);

/// <summary>
/// Addition: batches terminal output from a reader thread into few deliveries on the UI thread.
/// <list type="bullet">
/// <item>Idle terminal: the first chunk is delivered right away (no extra latency for keystroke echo).</item>
/// <item>Under load (e.g. <c>cat</c> of a big file): while a delivery is pending, new chunks are appended to it, and
/// deliveries are at least <c>minInterval</c> apart, so the UI thread and the terminal get one larger message
/// instead of one per network read. A batch that reaches <c>maxPending</c> is sent without waiting.</item>
/// <item>Backpressure: when <c>maxPending</c> bytes wait for the UI, <see cref="AppendAsync"/> waits until they have
/// been delivered, so a fast remote cannot grow memory without bound.</item>
/// </list>
/// Thread safe; deliveries never overlap.
/// </summary>
public sealed class OutputCoalescer : IDisposable
{
    private readonly Action<Action> _post;
    private readonly OutputSink _sink;
    private readonly long _minIntervalTicks;
    private readonly int _maxPending;
    private readonly Lock _lock = new();
    private readonly Lock _deliverLock = new();
    private readonly Action _flush;
    private const int InitialSize = 16 * 1024;
    private const int ShrinkAbove = 256 * 1024;
    private ArrayBufferWriter<byte> _pending = new(InitialSize);
    private ArrayBufferWriter<byte> _spare = new(InitialSize);
    private bool _scheduled;
    private long _lastFlush;
    private TaskCompletionSource? _drained;
    private Timer? _timer;
    private bool _timerArmed;
    private bool _disposed;

    /// <param name="post">Runs an action on the consumer thread (e.g. <c>Dispatcher.BeginInvoke</c>).</param>
    /// <param name="sink">Receives the batches, called through <paramref name="post"/>.</param>
    /// <param name="minInterval">Minimum time between two deliveries while output keeps coming.</param>
    /// <param name="maxPending">Bytes waiting for delivery before <see cref="AppendAsync"/> applies backpressure.</param>
    public OutputCoalescer(Action<Action> post, OutputSink sink, TimeSpan minInterval, int maxPending = 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentOutOfRangeException.ThrowIfNegative(minInterval.Ticks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPending);
        _post = post;
        _sink = sink;
        _minIntervalTicks = (long)(minInterval.TotalSeconds * Stopwatch.Frequency);
        _maxPending = maxPending;
        _flush = Flush;
        _lastFlush = Stopwatch.GetTimestamp() - _minIntervalTicks;
    }

    /// <summary>Number of batches delivered so far (diagnostics, tests).</summary>
    public int Deliveries { get; private set; }

    /// <summary>
    /// Copies <paramref name="data"/> into the pending batch and schedules a delivery. Completes synchronously unless
    /// more than <c>maxPending</c> bytes are waiting; then it completes once they have been delivered.
    /// </summary>
    public Task AppendAsync(ReadOnlySpan<byte> data, CancellationToken ct = default)
    {
        if (data.IsEmpty) return Task.CompletedTask;
        Task wait = Task.CompletedTask;
        bool postNow = false;
        lock (_lock)
        {
            if (_disposed) return Task.CompletedTask;
            data.CopyTo(_pending.GetSpan(data.Length));
            _pending.Advance(data.Length);

            if (!_scheduled)
            {
                _scheduled = true;
                var dueIn = _lastFlush + _minIntervalTicks - Stopwatch.GetTimestamp();
                if (dueIn <= 0) postNow = true;
                else ScheduleLater(dueIn);
            }

            if (_pending.WrittenCount >= _maxPending)
            {
                // A full batch is worth sending now: the interval is only there to collect small chunks.
                if (_timerArmed)
                {
                    _timerArmed = false;
                    _timer!.Change(Timeout.Infinite, Timeout.Infinite);
                    postNow = true;
                }
                _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _drained.Task;
            }
        }
        if (postNow) _post(_flush);
        return wait.IsCompleted ? wait : wait.WaitAsync(ct);
    }

    /// <summary>
    /// Posts a delivery of whatever is pending now, skipping the minimum interval. Call it before posting work that
    /// must come after the output (e.g. the "session ended" line), so the order on the consumer thread is kept.
    /// </summary>
    public void FlushSoon()
    {
        lock (_lock)
        {
            if (_disposed || _pending.WrittenCount == 0) return;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            _timerArmed = false;
            _scheduled = true;
        }
        _post(_flush);
    }

    /// <summary>Drops pending output and releases a waiting <see cref="AppendAsync"/>.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _pending.ResetWrittenCount();
            _drained?.TrySetResult();
            _drained = null;
        }
    }

    private void ScheduleLater(long dueInTicks)
    {
        var delay = TimeSpan.FromSeconds((double)dueInTicks / Stopwatch.Frequency);
        _timer ??= new Timer(static s => ((OutputCoalescer)s!).OnTimer(), this, Timeout.Infinite, Timeout.Infinite);
        _timer.Change(delay, Timeout.InfiniteTimeSpan);
        _timerArmed = true;
    }

    private void OnTimer()
    {
        lock (_lock)
        {
            // Disposed, or FlushSoon / a full batch already posted the flush.
            if (_disposed || !_timerArmed) return;
            _timerArmed = false;
        }
        _post(_flush);
    }

    /// <summary>Runs on the consumer thread.</summary>
    private void Flush()
    {
        lock (_deliverLock)
        {
            ArrayBufferWriter<byte> batch;
            lock (_lock)
            {
                _scheduled = false;
                _lastFlush = Stopwatch.GetTimestamp();
                if (_disposed || _pending.WrittenCount == 0) return;
                batch = _pending;
                _pending = _spare;
                _spare = batch;
                _drained?.TrySetResult();
                _drained = null;
            }
            try
            {
                Deliveries++;
                _sink(batch.WrittenSpan);
            }
            finally
            {
                batch.ResetWrittenCount();
                // Do not keep a large burst buffer around for an idle terminal.
                if (batch.Capacity > ShrinkAbove)
                    lock (_lock)
                        if (ReferenceEquals(_spare, batch)) _spare = new ArrayBufferWriter<byte>(InitialSize);
            }
        }
    }
}
