using System.Globalization;
using System.Text;

namespace Conduit.Core.Vnc;

/// <summary>How well the established VNC session is protected on the network.</summary>
public enum VncProtection
{
    /// <summary>Screen, keyboard and clipboard are readable on the network.</summary>
    None,

    /// <summary>Encrypted, but the server did not prove who it is (anonymous TLS).</summary>
    EncryptedUnverified,

    /// <summary>TLS with a server certificate that Windows or the user trusts.</summary>
    EncryptedVerified,
}

public sealed record VncCredentials(string? Username, string? Password);

/// <summary>What the server asks for. <see cref="NeedsUsername"/> false = only a password (classic VNC password).</summary>
public sealed record VncCredentialRequest(bool NeedsUsername);

/// <summary>
/// Identity a server presents. <see cref="KeyType"/> is <c>vnc-x509</c> (SHA-256 of the DER certificate) or <c>vnc-rsa</c>
/// (SHA-256 of the RA2 public key); the fingerprint is unpadded base64, the same format as SSH host keys.
/// </summary>
public sealed record VncServerIdentity(string KeyType, string Fingerprint)
{
    public const string X509 = "vnc-x509";
    public const string Rsa = "vnc-rsa";
}

/// <summary>
/// Decisions the handshake needs from the app. Called on a pool thread; implementations marshal to the UI thread.
/// </summary>
public interface IVncHandshakeCallbacks
{
    /// <summary>Stored credential, or ask the user. Null = the user cancelled.</summary>
    Task<VncCredentials?> GetCredentialsAsync(VncCredentialRequest request, CancellationToken ct);

    /// <summary>True when the user (or the store of trusted keys) accepts this server.</summary>
    Task<bool> VerifyServerAsync(VncServerIdentity identity, CancellationToken ct);

    /// <summary>
    /// The operating system trusts the server's certificate, so nothing is asked. Remember it: a later connection without
    /// any identity is then suspicious. A new certificate that is trusted the same way simply replaces it.
    /// </summary>
    Task RememberServerAsync(VncServerIdentity identity, CancellationToken ct);

    /// <summary>
    /// The server only offers a method that sends the username and password readable (or trivially breakable) over the
    /// network, or to a server that did not prove who it is. Always asked before credentials are requested for such a method.
    /// </summary>
    Task<bool> ConfirmExposedLoginAsync(CancellationToken ct);

    /// <summary>
    /// The server presents no identity (see <see cref="VncProtection"/>). The app checks if it trusted an identity of
    /// this server before and, if so, warns: someone may be intercepting. Return true to continue.
    /// </summary>
    Task<bool> ConfirmNoIdentityAsync(CancellationToken ct);
}

public enum VncError
{
    /// <summary>Not an RFB server, or it broke the protocol.</summary>
    Protocol,

    /// <summary>Server refused the connection before sign-in; <see cref="VncException.ServerReason"/> may say why.</summary>
    Refused,

    /// <summary>Wrong password / username, or too many attempts.</summary>
    AuthFailed,

    /// <summary>No sign-in method in common.</summary>
    NoSupportedSecurity,

    /// <summary>The user did not trust the server identity.</summary>
    ServerNotTrusted,

    /// <summary>TLS could not be set up.</summary>
    Tls,
}

public sealed class VncException(VncError error, string message, string? serverReason = null, Exception? inner = null)
    : Exception(message, inner)
{
    public VncError Error { get; } = error;

    /// <summary>Text from the server: untrusted, control characters already stripped, at most 300 characters.</summary>
    public string? ServerReason { get; } = serverReason;

    /// <summary>Text from a server, made safe to show: no control or format characters, at most 300 characters. Null when empty.</summary>
    public static string? CleanReason(string? untrusted)
    {
        if (untrusted is null)
        {
            return null;
        }
        var text = new StringBuilder();
        foreach (var rune in untrusted.EnumerateRunes())
        {
            // Format characters can reverse or hide the text around them.
            var keep = Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
            if (keep && text.Length + rune.Utf16SequenceLength > 300)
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
}
