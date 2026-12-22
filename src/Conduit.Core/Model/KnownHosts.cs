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
}

public enum HostKeyStatus
{
    /// <summary>No key of this type stored for host:port. Ask the user.</summary>
    Unknown,

    /// <summary>Same key as stored.</summary>
    Trusted,

    /// <summary>A key of this type is stored for host:port but the fingerprint differs. Warn loudly.</summary>
    Mismatch,
}

/// <summary>Addition: host key checks over <see cref="ConnectionDocument.KnownHosts"/>.</summary>
public static class KnownHostQueries
{
    public static HostKeyStatus CheckHostKey(this ConnectionDocument doc, string host, int port, string keyType, string fingerprint)
    {
        var entry = doc.FindKnownHost(host, port, keyType);
        if (entry is null) return HostKeyStatus.Unknown;
        return string.Equals(entry.Fingerprint, Normalize(fingerprint), StringComparison.Ordinal)
            ? HostKeyStatus.Trusted
            : HostKeyStatus.Mismatch;
    }

    /// <summary>Stores (or replaces) the trusted key of this type for host:port.</summary>
    public static KnownHost TrustHostKey(this ConnectionDocument doc, string host, int port, string keyType, string fingerprint)
    {
        var entry = doc.FindKnownHost(host, port, keyType);
        if (entry is null)
        {
            entry = new KnownHost { Host = NormalizeHost(host), Port = port, KeyType = keyType };
            doc.KnownHosts.Add(entry);
        }
        entry.Fingerprint = Normalize(fingerprint);
        entry.AddedUtc = DateTimeOffset.UtcNow;
        return entry;
    }

    /// <summary>The stored key of this type for host:port, or null.</summary>
    public static KnownHost? FindKnownHost(this ConnectionDocument doc, string host, int port, string keyType)
    {
        var h = NormalizeHost(host);
        return doc.KnownHosts.FirstOrDefault(k =>
            k.Port == port &&
            string.Equals(k.Host, h, StringComparison.Ordinal) &&
            string.Equals(k.KeyType, keyType, StringComparison.Ordinal));
    }

    private static string NormalizeHost(string host) => host.Trim().ToLowerInvariant();

    /// <summary>Accepts "SHA256:abc=" as well as "abc".</summary>
    private static string Normalize(string fingerprint)
    {
        var f = fingerprint.Trim();
        if (f.StartsWith("SHA256:", StringComparison.Ordinal)) f = f[7..];
        return f.TrimEnd('=');
    }
}
