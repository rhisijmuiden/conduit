namespace Conduit.Core.Vnc;

/// <summary>STUB: JuniorPiet implements.</summary>
public sealed class VncConnection : IAsyncDisposable
{
    private VncConnection() { }

    public VncProtection Protection => VncProtection.None;

    /// <summary>
    /// Security type noVNC still has to do itself (6 RA2ne, 16 Tight, 30 ARD, 113 MSLogonII), or null when the sign-in is
    /// already finished here.
    /// </summary>
    public int? PageSecurityType => null;

    /// <summary>
    /// Runs the RFB version + security handshake on a connected stream (takes ownership of it, also on failure).
    /// Throws <see cref="VncException"/>, IOException, or OperationCanceledException (also when the user cancels a prompt).
    /// </summary>
    public static Task<VncConnection> OpenAsync(Stream network, string host, IVncHandshakeCallbacks callbacks, CancellationToken ct) =>
        throw new NotImplementedException();

    /// <summary>Bytes for the page: first a synthetic handshake, then the server's data. 0 = end.</summary>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct) => throw new NotImplementedException();

    /// <summary>Bytes from the page. The page's own version / type choice is swallowed here, the rest goes to the server.</summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => throw new NotImplementedException();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
