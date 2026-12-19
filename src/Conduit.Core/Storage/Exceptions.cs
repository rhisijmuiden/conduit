namespace Conduit.Core.Storage;

/// <summary>
/// The file could not be decrypted: wrong master password, or the encrypted part / header was modified.
/// AES-GCM cannot tell these two apart, so both end up here.
/// </summary>
public sealed class WrongPasswordException : Exception
{
    public WrongPasswordException() : base("Wrong master password, or the file has been modified.") { }
    public WrongPasswordException(string message) : base(message) { }
    public WrongPasswordException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// The file is not a valid .cdx file: bad magic, truncated, unreadable header, unsupported version/KDF,
/// out-of-range KDF parameters, or decrypted content that is not a valid document.
/// </summary>
public sealed class CorruptFileException : Exception
{
    public CorruptFileException() : base("The connection file is corrupt.") { }
    public CorruptFileException(string message) : base(message) { }
    public CorruptFileException(string message, Exception inner) : base(message, inner) { }
}
