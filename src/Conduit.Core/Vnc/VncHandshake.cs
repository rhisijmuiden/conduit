using System.Buffers.Binary;
using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Tls;

namespace Conduit.Core.Vnc;

/// <param name="Transport">The network stream, or the TLS layer on top of it.</param>
internal sealed record VncHandshakeResult(Stream Transport, VncProtection Protection, int? PageSecurityType);

/// <summary>
/// Client side of the RFB version and security handshake, up to and including the SecurityResult
/// (https://github.com/rfbproto/rfbproto, including the VeNCrypt extension). Closing the stream is up to the caller.
/// </summary>
internal sealed class VncHandshake(Stream network, string host, IVncHandshakeCallbacks callbacks, CancellationToken ct)
{
    public const int None = 1;
    private const int VncAuth = 2;
    private const int Ra2Ne = 6;
    private const int Tight = 16;
    private const int VeNCrypt = 19;
    private const int Ard = 30;
    private const int MsLogon2 = 113;

    private const int Plain = 256;
    private const int TlsNone = 257;
    private const int TlsVnc = 258;
    private const int TlsPlain = 259;
    private const int X509None = 260;
    private const int X509Vnc = 261;
    private const int X509Plain = 262;

    private const int MaxReasonBytes = 64 * 1024;
    private const int MaxReasonChars = 300;

    /// <summary>
    /// Best first. VeNCrypt wins although its subtypes are only known after choosing it; there is no way back to this list.
    /// </summary>
    private static readonly int[] TypePreference = [VeNCrypt, None, Ra2Ne, Ard, VncAuth, Tight, MsLogon2];

    /// <summary>
    /// Verified TLS, then anonymous TLS, then nothing. Inside a group whatever needs the least from the user goes first,
    /// because it is not known yet if there is a username.
    /// </summary>
    private static readonly int[] SubtypePreference =
        [X509None, X509Vnc, X509Plain, TlsNone, TlsVnc, TlsPlain, None, VncAuth, Plain];

    public static readonly byte[] Version38 = "RFB 003.008\n"u8.ToArray();

    private Stream _stream = network;
    private VncProtection _protection = VncProtection.None;
    private int _minor;

    public async Task<VncHandshakeResult> RunAsync()
    {
        await NegotiateVersionAsync().ConfigureAwait(false);

        var type = _minor == 3
            ? await ReadDictatedTypeAsync().ConfigureAwait(false)
            : await ChooseTypeAsync().ConfigureAwait(false);

        // RA2ne does have a server key; the page has it checked. VeNCrypt depends on the subtype.
        if (type is not (VeNCrypt or Ra2Ne))
        {
            await ConfirmNoIdentityAsync().ConfigureAwait(false);
        }
        if (_minor != 3)
        {
            await WriteAsync([(byte)type]).ConfigureAwait(false);
        }
        if (type is Ra2Ne or Tight or Ard or MsLogon2)
        {
            return new VncHandshakeResult(_stream, _protection, type);
        }

        if (type == VeNCrypt)
        {
            type = await NegotiateVeNCryptAsync().ConfigureAwait(false);
        }
        await SignInAsync(type).ConfigureAwait(false);

        // Before 3.8 there is no result without authentication. A None inside TLS does get one.
        if (_minor == 8 || type != None)
        {
            await ReadSecurityResultAsync().ConfigureAwait(false);
        }
        return new VncHandshakeResult(_stream, _protection, null);
    }

    private async Task NegotiateVersionAsync()
    {
        // In two parts, so another kind of server with a short greeting fails at once instead of after a timeout.
        var prefix = await ReadAsync(4).ConfigureAwait(false);
        if (!prefix.AsSpan().SequenceEqual("RFB "u8))
        {
            throw NotVnc();
        }
        var version = Encoding.ASCII.GetString(await ReadAsync(8).ConfigureAwait(false));
        // Major 0 is an UltraVNC repeater, which first wants to know the target; not supported.
        if (version[3] != '.' || version[7] != '\n'
            || !int.TryParse(version.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(version.AsSpan(4, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || major < 3)
        {
            throw NotVnc();
        }

        // Apple says 3.889, RealVNC 4.x and 5.x. Versions in between (3.5, UltraVNC's 3.6) mean 3.3.
        _minor = major > 3 || minor >= 8 ? 8 : minor == 7 ? 7 : 3;
        await WriteAsync(Encoding.ASCII.GetBytes($"RFB 003.00{_minor}\n")).ConfigureAwait(false);
    }

    private static VncException NotVnc() => new(VncError.Protocol, "This is not a VNC server.");

    private async Task<int> ReadDictatedTypeAsync()
    {
        var type = await ReadUInt32Async().ConfigureAwait(false);
        if (type == 0)
        {
            throw await RefusedAsync().ConfigureAwait(false);
        }
        return type <= byte.MaxValue && TypePreference.Contains((int)type) ? (int)type : throw NoSupportedSecurity([type]);
    }

    private async Task<int> ChooseTypeAsync()
    {
        var count = await ReadByteAsync().ConfigureAwait(false);
        if (count == 0)
        {
            throw await RefusedAsync().ConfigureAwait(false);
        }
        var offered = await ReadAsync(count).ConfigureAwait(false);
        return Choose(TypePreference, Array.ConvertAll(offered, t => (uint)t));
    }

    private static int Choose(int[] preference, uint[] offered)
    {
        foreach (var type in preference)
        {
            if (offered.Contains((uint)type))
            {
                return type;
            }
        }
        throw NoSupportedSecurity(offered);
    }

    private static VncException NoSupportedSecurity(uint[] offered) =>
        new(VncError.NoSupportedSecurity, $"The VNC server offers no supported sign-in method (offered: {string.Join(", ", offered)}).");

    private async Task<VncException> RefusedAsync() =>
        new(VncError.Refused, "The VNC server refused the connection.", await ReadReasonAsync().ConfigureAwait(false));

    /// <summary>Agrees on a subtype and starts TLS if it has that. Returns the sign-in: None, VncAuth or Plain.</summary>
    private async Task<int> NegotiateVeNCryptAsync()
    {
        var version = await ReadAsync(2).ConfigureAwait(false);
        if (version[0] == 0 && version[1] < 2)
        {
            throw new VncException(VncError.NoSupportedSecurity, "The VNC server uses a VeNCrypt version that is too old.");
        }
        await WriteAsync([0, 2]).ConfigureAwait(false);
        if (await ReadByteAsync().ConfigureAwait(false) != 0)
        {
            throw new VncException(VncError.NoSupportedSecurity, "The VNC server does not support VeNCrypt 0.2.");
        }

        var count = await ReadByteAsync().ConfigureAwait(false);
        var list = await ReadAsync(count * 4).ConfigureAwait(false);
        var offered = new uint[count];
        for (var i = 0; i < count; i++)
        {
            offered[i] = BinaryPrimitives.ReadUInt32BigEndian(list.AsSpan(i * 4));
        }
        var subtype = Choose(SubtypePreference, offered);

        var verified = subtype is X509None or X509Vnc or X509Plain;
        if (!verified)
        {
            await ConfirmNoIdentityAsync().ConfigureAwait(false);
        }
        if (subtype == Plain && !await callbacks.ConfirmExposedLoginAsync(ct).ConfigureAwait(false))
        {
            throw Cancelled();
        }

        var choice = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(choice, subtype);
        await WriteAsync(choice).ConfigureAwait(false);
        if (subtype is None or VncAuth or Plain)
        {
            return subtype;
        }

        if (await ReadByteAsync().ConfigureAwait(false) != 1)
        {
            throw new VncException(VncError.Tls, "The VNC server could not start TLS.");
        }
        if (verified)
        {
            await StartVerifiedTlsAsync().ConfigureAwait(false);
        }
        else
        {
            await StartAnonymousTlsAsync().ConfigureAwait(false);
        }
        return subtype switch
        {
            X509None or TlsNone => None,
            X509Vnc or TlsVnc => VncAuth,
            _ => Plain,
        };
    }

    private async Task StartVerifiedTlsAsync()
    {
        var chainIsValid = false;
        var tls = new SslStream(_stream, leaveInnerStreamOpen: false);
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                AllowRenegotiation = false, // The certificate that was judged must stay the one in use.
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    // Judged below, before anything is sent: this callback cannot wait for the user.
                    chainIsValid = errors == SslPolicyErrors.None;
                    return certificate is not null;
                },
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw TlsFailed(ex);
        }

        if (tls.RemoteCertificate is not { } certificate)
        {
            throw TlsFailed(null);
        }
        if (!chainIsValid)
        {
            var fingerprint = Convert.ToBase64String(SHA256.HashData(certificate.GetRawCertData())).TrimEnd('=');
            if (!await callbacks.VerifyServerAsync(new VncServerIdentity(VncServerIdentity.X509, fingerprint), ct).ConfigureAwait(false))
            {
                throw new VncException(VncError.ServerNotTrusted, "The certificate of the VNC server is not trusted.");
            }
        }
        _stream = tls;
        _protection = VncProtection.EncryptedVerified;
    }

    private async Task StartAnonymousTlsAsync()
    {
        var network = _stream;
        var protocol = new TlsClientProtocol(network);
        try
        {
            await Task.Run(() => protocol.Connect(new AnonymousTlsClient()), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw TlsFailed(ex);
        }
        _stream = new BlockingTlsStream(network, protocol.Stream);
        _protection = VncProtection.EncryptedUnverified;
    }

    private static VncException TlsFailed(Exception? inner) =>
        new(VncError.Tls, "The TLS connection to the VNC server could not be set up.", inner: inner);

    private async Task ConfirmNoIdentityAsync()
    {
        if (!await callbacks.ConfirmNoIdentityAsync(ct).ConfigureAwait(false))
        {
            throw new VncException(VncError.ServerNotTrusted, "The VNC server does not prove its identity.");
        }
    }

    private Task SignInAsync(int type) => type switch
    {
        None => Task.CompletedTask,
        VncAuth => SignInWithPasswordAsync(),
        _ => SignInWithNameAsync(),
    };

    private async Task SignInWithPasswordAsync()
    {
        var challenge = await ReadAsync(16).ConfigureAwait(false);
        var credentials = await GetCredentialsAsync(needsUsername: false).ConfigureAwait(false);
        await WriteAsync(EncryptChallenge(challenge, credentials.Password)).ConfigureAwait(false);
    }

    private async Task SignInWithNameAsync()
    {
        var credentials = await GetCredentialsAsync(needsUsername: true).ConfigureAwait(false);
        var user = credentials.Username ?? "";
        var password = credentials.Password ?? "";
        var userLength = Encoding.UTF8.GetByteCount(user);
        var message = new byte[8 + userLength + Encoding.UTF8.GetByteCount(password)];
        try
        {
            BinaryPrimitives.WriteInt32BigEndian(message, userLength);
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), message.Length - 8 - userLength);
            Encoding.UTF8.GetBytes(user, message.AsSpan(8));
            Encoding.UTF8.GetBytes(password, message.AsSpan(8 + userLength));
            await WriteAsync(message).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }
    }

    private async Task<VncCredentials> GetCredentialsAsync(bool needsUsername) =>
        await callbacks.GetCredentialsAsync(new VncCredentialRequest(needsUsername), ct).ConfigureAwait(false) ?? throw Cancelled();

    private static OperationCanceledException Cancelled() => new("The VNC sign-in was cancelled.");

    /// <summary>
    /// VNC authentication: DES-ECB of the challenge, with the first 8 characters of the password as key and the bits of
    /// each key byte reversed. BouncyCastle, because .NET refuses weak keys such as that of an empty password.
    /// </summary>
    internal static byte[] EncryptChallenge(byte[] challenge, string? password)
    {
        var key = new byte[8];
        try
        {
            var length = Math.Min(password?.Length ?? 0, key.Length);
            Encoding.Latin1.GetBytes(password.AsSpan(0, length), key);
            for (var i = 0; i < key.Length; i++)
            {
                var reversed = 0;
                for (var bit = 0; bit < 8; bit++)
                {
                    reversed |= ((key[i] >> bit) & 1) << (7 - bit);
                }
                key[i] = (byte)reversed;
            }

            var des = new DesEngine();
            des.Init(true, new KeyParameter(key));
            var response = new byte[challenge.Length];
            for (var offset = 0; offset < challenge.Length; offset += des.GetBlockSize())
            {
                des.ProcessBlock(challenge, offset, response, offset);
            }
            return response;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task ReadSecurityResultAsync()
    {
        if (await ReadUInt32Async().ConfigureAwait(false) == 0)
        {
            return;
        }
        var reason = _minor == 8 ? await ReadReasonAsync().ConfigureAwait(false) : null;
        throw new VncException(VncError.AuthFailed, "The VNC server rejected the sign-in.", reason);
    }

    /// <summary>
    /// Length-prefixed text from the server, made safe to show. Null when there is none; a connection that breaks halfway
    /// must not hide the failure this text belongs to.
    /// </summary>
    private async Task<string?> ReadReasonAsync()
    {
        byte[] bytes = [];
        var count = 0;
        try
        {
            bytes = new byte[Math.Min(await ReadUInt32Async().ConfigureAwait(false), MaxReasonBytes)];
            count = await _stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        }
        catch (IOException) when (!ct.IsCancellationRequested)
        {
        }

        var text = new StringBuilder();
        foreach (var rune in Encoding.UTF8.GetString(bytes, 0, count).EnumerateRunes())
        {
            // Format characters can reverse or hide the text around them.
            var keep = Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
            if (keep && text.Length + rune.Utf16SequenceLength > MaxReasonChars)
            {
                break;
            }
            if (keep)
            {
                text.Append(rune);
            }
        }
        var reason = text.ToString().Trim();
        return reason.Length == 0 ? null : reason;
    }

    private async Task<byte[]> ReadAsync(int count)
    {
        var bytes = new byte[count];
        await _stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        return bytes;
    }

    private async Task<byte> ReadByteAsync() => (await ReadAsync(1).ConfigureAwait(false))[0];

    private async Task<uint> ReadUInt32Async() => BinaryPrimitives.ReadUInt32BigEndian(await ReadAsync(4).ConfigureAwait(false));

    private async Task WriteAsync(byte[] bytes) => await _stream.WriteAsync(bytes, ct).ConfigureAwait(false);
}
