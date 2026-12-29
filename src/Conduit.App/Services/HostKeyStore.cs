using System.Windows;
using Conduit.Core.Model;

namespace Conduit.App.Services;

/// <summary>Trusted SSH host keys and VNC server identities. Implementations are called from the UI thread.</summary>
public interface IHostKeyStore
{
    /// <param name="stored">On a mismatch: the key trusted before, possibly of another type.</param>
    /// <returns>Null when no file is open (locked): nothing can be verified, so the key must be refused.</returns>
    HostKeyStatus? Check(string host, int port, string keyType, string fingerprint, out KnownHost? stored);

    void Trust(string host, int port, string keyType, string fingerprint);
}

/// <summary>
/// Keeps host keys in the open <see cref="ConnectionDocument"/> (<see cref="ConnectionDocument.KnownHosts"/>),
/// so they are encrypted with the file and shared through master exports. Trusting marks the file dirty.
/// </summary>
public sealed class DocumentHostKeyStore(Func<ConnectionDocument?> document, Action markDirty) : IHostKeyStore
{
    public HostKeyStatus? Check(string host, int port, string keyType, string fingerprint, out KnownHost? stored)
    {
        stored = null;
        if (document() is not { } doc) return null;
        return doc.CheckHostKey(host, port, keyType, fingerprint, out stored);
    }

    public void Trust(string host, int port, string keyType, string fingerprint)
    {
        if (document() is not { } doc) return;
        doc.TrustHostKey(host, port, keyType, fingerprint);
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.Invoke(markDirty);
        else markDirty();
    }
}
