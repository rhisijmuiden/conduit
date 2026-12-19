using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Serialization;
using Konscious.Security.Cryptography;

namespace Conduit.Core.Storage;

/// <summary>
/// Reads and writes the encrypted .cdx file:
/// <c>"CDX1" | header length (uint32 LE) | header JSON | ciphertext | tag (16)</c>.
/// AES-256-GCM, key = Argon2id(masterPassword, salt), AAD = magic + header bytes.
/// </summary>
public static class ConnectionFile
{
    private static readonly byte[] Magic = "CDX1"u8.ToArray();
    private const int KeySize = 32;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int MaxHeaderLength = 64 * 1024;

    // Upper bounds for KDF params read from a file, so a crafted header cannot make us allocate/spin forever.
    private const int MaxMemoryKiB = 4 * 1024 * 1024; // 4 GiB
    private const int MaxIterations = 100;
    private const int MaxParallelism = 64;

    /// <summary>
    /// Plaintext size of the last document loaded or saved: the initial size of the next serialization buffer, so a
    /// save normally needs one buffer instead of a chain of doublings (each of which has to be wiped).
    /// </summary>
    private static int s_plaintextSizeHint = 64 * 1024;

    /// <summary>KDF parameters used for new saves. Tests lower this to stay fast.</summary>
    internal static KdfParameters SaveKdf { get; set; } = KdfParameters.Default;

    public static Task SaveAsync(string path, ConnectionDocument doc, ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
        => SaveAsync(path, doc, masterPassword, SaveKdf, ct);

    internal static async Task SaveAsync(string path, ConnectionDocument doc, ReadOnlyMemory<char> masterPassword, KdfParameters kdf, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(doc);
        if (masterPassword.IsEmpty)
            throw new ArgumentException("Master password must not be empty.", nameof(masterPassword));

        var bytes = await Task.Run(() => Encrypt(doc, masterPassword, kdf), ct).ConfigureAwait(false);
        await WriteAtomicAsync(path, bytes, ct).ConfigureAwait(false);
    }

    public static async Task<ConnectionDocument> LoadAsync(string path, ReadOnlyMemory<char> masterPassword, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return await Task.Run(() => Decrypt(bytes, masterPassword), ct).ConfigureAwait(false);
    }

    public static async Task ChangePasswordAsync(string path, ReadOnlyMemory<char> oldPw, ReadOnlyMemory<char> newPw, CancellationToken ct = default)
    {
        var doc = await LoadAsync(path, oldPw, ct).ConfigureAwait(false);
        await SaveAsync(path, doc, newPw, ct).ConfigureAwait(false);
    }

    internal static byte[] Encrypt(ConnectionDocument doc, ReadOnlyMemory<char> masterPassword, KdfParameters kdf)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var header = new CdxHeader
        {
            MemoryKiB = kdf.MemoryKiB,
            Iterations = kdf.Iterations,
            Parallelism = kdf.Parallelism,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
        };
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, CdxHeaderJsonContext.Default.CdxHeader);
        var aad = BuildAad(headerBytes);

        // Serialize straight into a pinned buffer that is zeroed afterwards (no intermediate strings, no ArrayPool).
        // The secrets themselves are still managed strings in the model; that is outside this method.
        using var plaintextBuffer = new SensitiveBufferWriter(Volatile.Read(ref s_plaintextSizeHint) + 4096);
        using (var writer = new Utf8JsonWriter(plaintextBuffer))
            JsonSerializer.Serialize(writer, doc, ConduitJsonContext.Default.ConnectionDocument);
        var plaintext = plaintextBuffer.WrittenSpan;
        Volatile.Write(ref s_plaintextSizeHint, plaintext.Length);

        var key = DeriveKey(masterPassword, salt, kdf);
        try
        {
            var output = new byte[aad.Length + plaintext.Length + TagSize];
            aad.CopyTo(output, 0);
            var cipher = output.AsSpan(aad.Length, plaintext.Length);
            var tag = output.AsSpan(aad.Length + plaintext.Length, TagSize);
            using var gcm = new AesGcm(key, TagSize);
            gcm.Encrypt(nonce, plaintext, cipher, tag, aad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static ConnectionDocument Decrypt(byte[] file, ReadOnlyMemory<char> masterPassword)
    {
        if (file.Length < Magic.Length + 4 || !file.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new CorruptFileException("Not a Conduit connection file.");

        var headerLength = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(Magic.Length, 4));
        var headerStart = Magic.Length + 4;
        if (headerLength == 0 || headerLength > MaxHeaderLength || headerStart + (long)headerLength + TagSize > file.Length)
            throw new CorruptFileException("Invalid header length.");

        var headerBytes = file.AsSpan(headerStart, (int)headerLength);
        var header = ParseHeader(headerBytes, out var salt, out var nonce);
        var kdf = new KdfParameters(header.MemoryKiB, header.Iterations, header.Parallelism);

        var aadLength = headerStart + (int)headerLength;
        var aad = file.AsSpan(0, aadLength);
        var cipherLength = file.Length - aadLength - TagSize;
        var cipher = file.AsSpan(aadLength, cipherLength);
        var tag = file.AsSpan(aadLength + cipherLength, TagSize);

        // Pinned: the GC must not leave moved copies of the plaintext behind. Zeroed in finally.
        var plaintext = GC.AllocateUninitializedArray<byte>(cipherLength, pinned: true);
        Volatile.Write(ref s_plaintextSizeHint, cipherLength);
        var key = DeriveKey(masterPassword, salt, kdf);
        try
        {
            using (var gcm = new AesGcm(key, TagSize))
            {
                try
                {
                    gcm.Decrypt(nonce, cipher, tag, plaintext, aad);
                }
                catch (AuthenticationTagMismatchException ex)
                {
                    throw new WrongPasswordException("Wrong master password, or the file has been modified.", ex);
                }
            }

            try
            {
                return JsonSerializer.Deserialize(plaintext, ConduitJsonContext.Default.ConnectionDocument)
                       ?? throw new CorruptFileException("Empty document.");
            }
            catch (JsonException ex)
            {
                throw new CorruptFileException("The decrypted document is not valid.", ex);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static CdxHeader ParseHeader(ReadOnlySpan<byte> headerBytes, out byte[] salt, out byte[] nonce)
    {
        CdxHeader? header;
        try
        {
            header = JsonSerializer.Deserialize(headerBytes, CdxHeaderJsonContext.Default.CdxHeader);
            if (header is null)
                throw new CorruptFileException("Missing header.");
            salt = Convert.FromBase64String(header.Salt);
            nonce = Convert.FromBase64String(header.Nonce);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new CorruptFileException("Unreadable header.", ex);
        }

        if (header.Version != 1)
            throw new CorruptFileException($"Unsupported file version {header.Version}.");
        if (header.Kdf != "argon2id")
            throw new CorruptFileException($"Unsupported KDF '{header.Kdf}'.");
        if (salt.Length != SaltSize || nonce.Length != NonceSize)
            throw new CorruptFileException("Invalid salt or nonce.");
        if (header.Iterations is < 1 or > MaxIterations
            || header.Parallelism is < 1 or > MaxParallelism
            || header.MemoryKiB < 8 * header.Parallelism || header.MemoryKiB > MaxMemoryKiB)
            throw new CorruptFileException("KDF parameters out of range.");
        return header;
    }

    private static byte[] BuildAad(byte[] headerBytes)
    {
        var aad = new byte[Magic.Length + 4 + headerBytes.Length];
        Magic.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(aad.AsSpan(Magic.Length, 4), (uint)headerBytes.Length);
        headerBytes.CopyTo(aad, Magic.Length + 4);
        return aad;
    }

    private static byte[] DeriveKey(ReadOnlyMemory<char> password, byte[] salt, KdfParameters kdf)
    {
        var passwordBytes = new byte[Encoding.UTF8.GetByteCount(password.Span)];
        Encoding.UTF8.GetBytes(password.Span, passwordBytes);
        try
        {
            // Konscious keeps a reference to passwordBytes (no copy; zeroed below). Cost at the default 64 MiB / t=3 / p=2:
            // ~130-150 ms on a 4-core dev box (see DevPiet report); SaveAsync/LoadAsync run it on the thread pool.
            // TODO(SecPiet): Konscious does not clear its 64 MiB lane memory after hashing; the key can be recomputed
            // from it until the GC reuses that memory. A zeroing Argon2 (libsodium, Isopoh) would fix that.
            using var argon = new Argon2id(passwordBytes)
            {
                Salt = salt,
                MemorySize = kdf.MemoryKiB,
                Iterations = kdf.Iterations,
                DegreeOfParallelism = kdf.Parallelism,
            };
            return argon.GetBytes(KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var fullPath = Path.GetFullPath(path);
        var tempPath = fullPath + ".tmp";
        var backupPath = fullPath + ".bak";

        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(fullPath))
            File.Replace(tempPath, fullPath, backupPath, ignoreMetadataErrors: true);
        else
            File.Move(tempPath, fullPath);
    }
}
