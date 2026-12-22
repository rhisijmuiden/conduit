using System.IO;
using Conduit.Core.Model;
using Conduit.Core.Storage;

namespace Conduit.App.Services;

/// <summary>
/// The open, unlocked connection file: document, path and the master password (kept as a char array
/// so it can be wiped on lock / close). One instance per unlocked file.
/// </summary>
public sealed class DocumentSession : IDisposable
{
    private char[] _password;

    private DocumentSession(string path, ConnectionDocument document, char[] password)
    {
        FilePath = path;
        Document = document;
        _password = password;
    }

    public string FilePath { get; private set; }

    public string FileName => Path.GetFileName(FilePath);

    public ConnectionDocument Document { get; private set; }

    /// <summary>Takes ownership of <paramref name="password"/>; it is wiped on Dispose.</summary>
    public static async Task<DocumentSession> OpenAsync(string path, char[] password, CancellationToken ct = default)
    {
        var doc = await ConnectionFile.LoadAsync(path, password, ct);
        return new DocumentSession(path, doc, password);
    }

    /// <summary>Creates and saves a new, empty file. Takes ownership of <paramref name="password"/>.</summary>
    public static async Task<DocumentSession> CreateAsync(string path, char[] password, CancellationToken ct = default)
    {
        var doc = new ConnectionDocument();
        await ConnectionFile.SaveAsync(path, doc, password, ct);
        return new DocumentSession(path, doc, password);
    }

    public Task SaveAsync(CancellationToken ct = default) =>
        ConnectionFile.SaveAsync(FilePath, Document, _password, ct);

    /// <summary>Saves under a new path; <paramref name="newPassword"/> (owned) replaces the master password when given.</summary>
    public async Task SaveAsAsync(string path, char[]? newPassword, CancellationToken ct = default)
    {
        var password = newPassword ?? _password;
        await ConnectionFile.SaveAsync(path, Document, password, ct);
        if (newPassword is not null && !ReferenceEquals(newPassword, _password))
        {
            SecretText.Clear(_password);
            _password = newPassword;
        }
        FilePath = path;
    }

    /// <summary>Checks <paramref name="current"/>, re-encrypts the file with <paramref name="newPassword"/> (owned, wiped on failure).</summary>
    public async Task ChangePasswordAsync(char[] current, char[] newPassword, CancellationToken ct = default)
    {
        try
        {
            if (!SecretText.Equal(current, _password))
                throw new WrongPasswordException();
            // Re-encrypts by saving the whole document, so pending edits end up in the new file too
            // (ConnectionFile.ChangePasswordAsync would only re-encrypt what is on disk).
            await ConnectionFile.SaveAsync(FilePath, Document, newPassword, ct);
        }
        catch
        {
            SecretText.Clear(newPassword);
            throw;
        }
        SecretText.Clear(_password);
        _password = newPassword;

        // The .bak of that save is still encrypted with the old password; a leaked old password must not open it.
        ConnectionFile.DeleteBackup(FilePath);
    }

    public void Dispose()
    {
        SecretText.Clear(_password);
        _password = [];
    }
}
