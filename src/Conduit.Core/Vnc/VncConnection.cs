namespace Conduit.Core.Vnc;

/// <summary>
/// A VNC connection of which the version and security handshake is done here, behind a stream that looks like a fresh
/// RFB 3.8 server to noVNC. One reader and one writer may be active at the same time.
/// </summary>
/// <remarks>
/// When <see cref="PageSecurityType"/> is set and the real server speaks 3.3 or 3.7, a failed sign-in reaches the page as
/// a SecurityResult without the reason that 3.8 promises. The server closes the connection right after it, so the page
/// still ends with a failure, only without a text.
/// </remarks>
public sealed class VncConnection : IAsyncDisposable
{
    private readonly Stream _network;
    private readonly Stream _transport;
    private readonly byte _offeredType;

    // Page to server: what the page still has to say before its bytes are passed on.
    private readonly TaskCompletionSource _versionReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _typeReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _pageVersion = new byte[VncHandshake.Version38.Length];
    private int _pageVersionLength;
    private bool _typeChosen;

    // Server to page: the synthetic handshake that is not delivered yet.
    private ReadOnlyMemory<byte> _pending = VncHandshake.Version38;
    private int _step;

    private VncConnection(Stream network, VncHandshakeResult result)
    {
        _network = network;
        _transport = result.Transport;
        Protection = result.Protection;
        PageSecurityType = result.PageSecurityType;
        _offeredType = (byte)(result.PageSecurityType ?? VncHandshake.None);
    }

    public VncProtection Protection { get; }

    /// <summary>
    /// Security type noVNC still has to do itself (6 RA2ne, 16 Tight, 30 ARD, 113 MSLogonII), or null when the sign-in is
    /// already finished here.
    /// </summary>
    public int? PageSecurityType { get; }

    /// <summary>
    /// Runs the RFB version + security handshake on a connected stream (takes ownership of it, also on failure).
    /// Throws <see cref="VncException"/>, IOException, or OperationCanceledException (also when the user cancels a prompt).
    /// </summary>
    // Task.Run: a read that completes synchronously must not bring the callbacks to the caller's (UI) thread.
    public static Task<VncConnection> OpenAsync(Stream network, string host, IVncHandshakeCallbacks callbacks, CancellationToken ct) =>
        Task.Run(() => OpenCoreAsync(network, host, callbacks, ct), CancellationToken.None);

    private static async Task<VncConnection> OpenCoreAsync(Stream network, string host, IVncHandshakeCallbacks callbacks, CancellationToken ct)
    {
        try
        {
            VncHandshakeResult result;
            // Closing the stream also ends the blocking reads of the anonymous TLS handshake.
            await using (ct.Register(network.Dispose).ConfigureAwait(false))
            {
                result = await new VncHandshake(network, host, callbacks, ct).RunAsync().ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            return new VncConnection(network, result);
        }
        catch (Exception ex)
        {
            await network.DisposeAsync().ConfigureAwait(false);
            if (ct.IsCancellationRequested && ex is not OperationCanceledException)
            {
                throw new OperationCanceledException("The VNC connection attempt was cancelled.", ex, ct);
            }
            throw;
        }
    }

    /// <summary>Bytes for the page: first a synthetic handshake, then the server's data. 0 = end.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct)
    {
        while (_pending.IsEmpty)
        {
            switch (_step)
            {
                case 0:
                    await _versionReceived.Task.WaitAsync(ct).ConfigureAwait(false);
                    _pending = new byte[] { 1, _offeredType };
                    _step = 1;
                    break;
                case 1:
                    await _typeReceived.Task.WaitAsync(ct).ConfigureAwait(false);
                    _pending = PageSecurityType is null ? new byte[4] : ReadOnlyMemory<byte>.Empty; // SecurityResult OK
                    _step = 2;
                    break;
                default:
                    return await _transport.ReadAsync(buffer, ct).ConfigureAwait(false);
            }
        }

        var count = Math.Min(buffer.Length, _pending.Length);
        _pending[..count].CopyTo(buffer);
        _pending = _pending[count..];
        return count;
    }

    /// <summary>Bytes from the page. The page's own version / type choice is swallowed here, the rest goes to the server.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (!_typeChosen)
        {
            data = TakePageHandshake(data);
        }
        if (!data.IsEmpty)
        {
            await _transport.WriteAsync(data, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Consumes the page's version and security type; returns what comes after them.</summary>
    private ReadOnlyMemory<byte> TakePageHandshake(ReadOnlyMemory<byte> data)
    {
        var missing = Math.Min(_pageVersion.Length - _pageVersionLength, data.Length);
        if (missing > 0)
        {
            data[..missing].CopyTo(_pageVersion.AsMemory(_pageVersionLength));
            _pageVersionLength += missing;
            data = data[missing..];
            if (_pageVersionLength == _pageVersion.Length)
            {
                if (!_pageVersion.AsSpan().SequenceEqual(VncHandshake.Version38))
                {
                    throw FailPage("The VNC page answered with an unexpected protocol version.");
                }
                _versionReceived.TrySetResult();
            }
        }

        if (data.IsEmpty)
        {
            return data;
        }
        if (data.Span[0] != _offeredType)
        {
            throw FailPage("The VNC page chose a security type that was not offered.");
        }
        _typeChosen = true;
        _typeReceived.TrySetResult();
        return data[1..];
    }

    private VncException FailPage(string message)
    {
        var error = new VncException(VncError.Protocol, message);
        StopWaiting(error);
        return error;
    }

    /// <summary>Wakes a reader that waits for an answer of the page that will never come.</summary>
    private void StopWaiting(Exception error)
    {
        foreach (var waiter in new[] { _versionReceived, _typeReceived })
        {
            if (waiter.TrySetException(error))
            {
                _ = waiter.Task.Exception; // Observed: there may be no reader.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopWaiting(new ObjectDisposedException(nameof(VncConnection)));
        // The network first: it ends reads and writes that are still running inside a TLS layer.
        await _network.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
