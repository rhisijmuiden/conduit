namespace Conduit.Core.Model;

/// <summary>
/// Addition: an SSH host key the user trusted. Stored in the document (not secret), so it travels with
/// master exports and colleagues start with the same trusted keys.
/// </summary>
public sealed class KnownHost
{
    /// <summary>Address as used to connect, trimmed and lower case.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; }

    /// <summary>Host key algorithm, e.g. <c>ssh-ed25519</c>.</summary>
    public string KeyType { get; set; } = "";

    /// <summary>SHA-256 fingerprint, unpadded base64 like OpenSSH prints it (without the "SHA256:" prefix).</summary>
    public string Fingerprint { get; set; } = "";

    public DateTimeOffset? AddedUtc { get; set; }

    /// <summary>Only the connection server says so; the user has not accepted this key yet.</summary>
    public bool FromServer { get; set; }
}

public enum HostKeyStatus
{
    /// <summary>No key stored for host:port. Ask the user.</summary>
    Unknown,

    /// <summary>Same key as stored.</summary>
    Trusted,

    /// <summary>
    /// Same key as the connection server gave. Still ask: whoever takes over that server must not be able to make a
    /// machine in the middle look trusted.
    /// </summary>
    Vouched,

    /// <summary>
    /// Another key is stored for host:port, of the same or of a different type. Warn loudly: offering a key type the
    /// user has not seen before is what an attacker in the middle does to get the calm "first connection" question.
    /// </summary>
    Mismatch,
}

/// <summary>Addition: host key checks over <see cref="ConnectionDocument.KnownHosts"/>.</summary>
public static class KnownHostQueries
{
    /// <param name="stored">On a mismatch: the key trusted before (the one of the offered type when there is one).</param>
    public static HostKeyStatus CheckHostKey(this ConnectionDocument doc, string host, int port, string keyType, string fingerprint, out KnownHost? stored)
    {
        stored = null;
        var offered = Normalize(fingerprint);
        foreach (var entry in doc.KnownHosts)
        {
            if (!entry.IsFor(host, port)) continue;
            // The fingerprint covers the whole public key, so the same key is trusted under any algorithm name
            // (one RSA key is offered as ssh-rsa, rsa-sha2-256 or rsa-sha2-512).
            if (string.Equals(entry.Fingerprint, offered, StringComparison.Ordinal))
            {
                stored = null;
                return entry.FromServer ? HostKeyStatus.Vouched : HostKeyStatus.Trusted;
            }
            if (stored is null || string.Equals(entry.KeyType, keyType, StringComparison.Ordinal))
                stored = entry;
        }
        return stored is null ? HostKeyStatus.Unknown : HostKeyStatus.Mismatch;
    }

    public static HostKeyStatus CheckHostKey(this ConnectionDocument doc, string host, int port, string keyType, string fingerprint) =>
        doc.CheckHostKey(host, port, keyType, fingerprint, out _);

    /// <summary>Stores the trusted key for host:port. Replaces every key stored for it, whatever the type.</summary>
    public static KnownHost TrustHostKey(this ConnectionDocument doc, string host, int port, string keyType, string fingerprint)
    {
        doc.KnownHosts.RemoveAll(k => k.IsFor(host, port));
        var entry = new KnownHost
        {
            Host = NormalizeHost(host),
            Port = port,
            KeyType = keyType,
            Fingerprint = Normalize(fingerprint),
            AddedUtc = DateTimeOffset.UtcNow,
        };
        doc.KnownHosts.Add(entry);
        return entry;
    }

    internal static bool IsFor(this KnownHost entry, string host, int port) =>
        entry.Port == port && string.Equals(entry.Host, NormalizeHost(host), StringComparison.Ordinal);

    private static string NormalizeHost(string host) => host.Trim().ToLowerInvariant();

    /// <summary>Accepts "SHA256:abc=" as well as "abc".</summary>
    private static string Normalize(string fingerprint)
    {
        var f = fingerprint.Trim();
        if (f.StartsWith("SHA256:", StringComparison.Ordinal)) f = f[7..];
        return f.TrimEnd('=');
    }
}
