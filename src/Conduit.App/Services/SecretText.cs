using System.Runtime.InteropServices;
using System.Security;

namespace Conduit.App.Services;

/// <summary>
/// Moves passwords out of a PasswordBox without creating a managed string.
/// Callers own the returned array and must clear it with <see cref="Clear"/> after use.
/// </summary>
public static class SecretText
{
    public static char[] ToChars(SecureString secure)
    {
        ArgumentNullException.ThrowIfNull(secure);
        var ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.SecureStringToGlobalAllocUnicode(secure);
            var chars = new char[secure.Length];
            Marshal.Copy(ptr, chars, 0, chars.Length);
            return chars;
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr);
        }
    }

    public static void Clear(char[]? chars)
    {
        if (chars is not null) Array.Clear(chars);
    }

    public static bool Equal(char[] a, char[] b) => a.AsSpan().SequenceEqual(b);
}
