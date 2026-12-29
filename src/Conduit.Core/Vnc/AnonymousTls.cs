using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace Conduit.Core.Vnc;

/// <summary>
/// TLS client for the VeNCrypt TLS* subtypes: no certificates at all, so it only protects against listening in. SslStream
/// cannot do this. TLS 1.2, because 1.3 has no anonymous key exchange.
/// </summary>
internal sealed class AnonymousTlsClient() : DefaultTlsClient(new BcTlsCrypto())
{
    private static readonly int[] AnonymousSuites =
    [
        CipherSuite.TLS_ECDH_anon_WITH_AES_256_CBC_SHA,
        CipherSuite.TLS_ECDH_anon_WITH_AES_128_CBC_SHA,
        CipherSuite.TLS_DH_anon_WITH_AES_256_GCM_SHA384,
        CipherSuite.TLS_DH_anon_WITH_AES_128_GCM_SHA256,
        CipherSuite.TLS_DH_anon_WITH_AES_256_CBC_SHA256,
        CipherSuite.TLS_DH_anon_WITH_AES_128_CBC_SHA256,
        CipherSuite.TLS_DH_anon_WITH_AES_256_CBC_SHA,
        CipherSuite.TLS_DH_anon_WITH_AES_128_CBC_SHA,
    ];

    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.TLSv12.Only();

    protected override int[] GetSupportedCipherSuites() => TlsUtilities.GetSupportedCipherSuites(Crypto, AnonymousSuites);

    public override TlsDHGroupVerifier GetDHGroupVerifier() => new AnyGroupVerifier();

    /// <summary>Only called for a server with a certificate, which was not offered.</summary>
    public override TlsAuthentication GetAuthentication() => throw new TlsFatalAlert(AlertDescription.handshake_failure);

    /// <summary>
    /// BouncyCastle only accepts well-known groups, while VNC servers often generate their own (TigerVNC long used 1024
    /// bits). The upper limit keeps a server from burning our CPU.
    /// </summary>
    private sealed class AnyGroupVerifier : TlsDHGroupVerifier
    {
        public bool Accept(DHGroup group) => group.P.BitLength is >= 1024 and <= 8192;
    }
}

/// <summary>
/// Async access to BouncyCastle's blocking TLS stream. Its inherited async methods allow one operation at a time, so a
/// pending read would block every write; the synchronous Read and Write do work side by side. Cancelling an operation
/// closes the connection, because there is no other way to end a blocked read.
/// </summary>
// TODO(DevPiet): keeps one pool thread blocked per session. The non-blocking mode of TlsClientProtocol
// (OfferInput/ReadOutput) would avoid that, at the price of our own locking.
internal sealed class BlockingTlsStream(Stream network, Stream tls) : Stream
{
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = await RunAsync(() => Read(buffer.Span), cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            // Closing the socket to cancel can look like a normal end of the stream.
            cancellationToken.ThrowIfCancellationRequested();
        }
        return count;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        await RunAsync(() =>
        {
            tls.Write(buffer.Span);
            return 0;
        }, cancellationToken).ConfigureAwait(false);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private async Task<int> RunAsync(Func<int> operation, CancellationToken ct)
    {
        await using (ct.Register(network.Dispose).ConfigureAwait(false))
        {
            try
            {
                return await Task.Run(operation, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                // BouncyCastle and a closed socket also throw other types; callers count on IOException.
                throw ex as IOException ?? new IOException("The TLS connection failed.", ex);
            }
        }
    }

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return tls.Read(buffer);
        }
        catch (TlsNoCloseNotifyException)
        {
            return 0; // Many servers just hang up.
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override void Write(byte[] buffer, int offset, int count) => tls.Write(buffer, offset, count);
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Without close_notify: sending it could block on a connection that is already stuck.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            network.Dispose();
        }
        base.Dispose(disposing);
    }
}
