using System.Security.Cryptography;
using System.Text;

namespace Conduit.App.Services;

/// <summary>
/// Optional GitHub token for update checks against the private repository. Read from the environment variable
/// <c>CONDUIT_UPDATE_TOKEN</c>, else from settings.json where it is stored DPAPI protected (current user).
/// </summary>
public static class UpdateToken
{
    public const string EnvironmentVariable = "CONDUIT_UPDATE_TOKEN";
    private static readonly byte[] Entropy = "Conduit.UpdateToken.v1"u8.ToArray();

    public static string? Read(AppSettings settings)
    {
        var env = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        return Unprotect(settings.UpdateTokenProtected);
    }

    public static bool FromEnvironment => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable));

    public static string? Protect(string? token) =>
        string.IsNullOrWhiteSpace(token)
            ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token.Trim()), Entropy, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? protectedToken)
    {
        if (string.IsNullOrEmpty(protectedToken)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedToken), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // other user / machine, or garbage: ignore
        }
    }
}
