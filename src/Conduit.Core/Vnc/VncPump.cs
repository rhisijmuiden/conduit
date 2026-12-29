namespace Conduit.Core.Vnc;

/// <summary>
/// Server to page copy loop with acknowledged flow control: a page that cannot keep up slows the server down instead of
/// filling the memory. One <see cref="RunAsync"/> per instance.
/// </summary>
public sealed class VncPump(Func<ReadOnlyMemory<byte>, Task> deliver, int window = 4 * 1024 * 1024)
{
    private const int BufferSize = 128 * 1024;

    private readonly Lock _lock = new();
    private long _unacknowledged;
    private TaskCompletionSource? _roomAvailable;

    /// <summary>Reads until end of stream (returns) or failure (throws). Pauses while <c>window</c> bytes are not acknowledged.</summary>
    public async Task RunAsync(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await WaitForRoomAsync().WaitAsync(ct).ConfigureAwait(false);

            int count;
            try
            {
                count = await read(buffer, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ct.IsCancellationRequested && ex is not OperationCanceledException)
            {
                throw new OperationCanceledException("The VNC session was closed.", ex, ct);
            }
            if (count == 0)
            {
                return;
            }

            // Counted first: the page may acknowledge before deliver returns.
            lock (_lock)
            {
                _unacknowledged += count;
            }
            await deliver(buffer.AsMemory(0, count)).WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>The page processed this many more bytes. Thread safe; bogus values never raise the window above its size.</summary>
    public void Acknowledge(int bytes)
    {
        if (bytes <= 0)
        {
            return;
        }
        lock (_lock)
        {
            _unacknowledged = Math.Max(0, _unacknowledged - bytes);
            if (_unacknowledged < window)
            {
                _roomAvailable?.TrySetResult();
                _roomAvailable = null;
            }
        }
    }

    private Task WaitForRoomAsync()
    {
        lock (_lock)
        {
            if (_unacknowledged < window)
            {
                return Task.CompletedTask;
            }
            _roomAvailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _roomAvailable.Task;
        }
    }
}
