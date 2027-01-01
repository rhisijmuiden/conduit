using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Conduit.Server.Admin;

internal interface ISetupCodes
{
    /// <summary>True once for the last code that was made, while it is valid.</summary>
    Task<bool> RedeemAsync(string code, CancellationToken ct);
}

/// <summary>
/// Opens the settings page. The code comes from a command on the server itself, so the page works before Microsoft sign-in
/// does, and also when a wrong setting broke that.
/// </summary>
internal sealed class SetupCodes(NpgsqlDataSource database) : ISetupCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const string Alphabet = "ABCDEFGHJKMNPQRSTVWXYZ0123456789";   // 32 characters, without I, L, O and U
    private const int Length = 20;   // 100 bits: not to be guessed

    /// <summary>Replaces the previous code.</summary>
    public async Task<string> CreateAsync(CancellationToken ct)
    {
        var code = RandomNumberGenerator.GetString(Alphabet, Length);
        await using var command = database.CreateCommand("""
            insert into setup_code (hash, expires_at) values ($1, now() + $2)
            on conflict (only_row) do update set hash = excluded.hash, expires_at = excluded.expires_at
            """);
        command.Parameters.AddWithValue(Hash(code));
        command.Parameters.AddWithValue(Lifetime);
        await command.ExecuteNonQueryAsync(ct);
        return string.Join('-', code.Chunk(5).Select(part => new string(part)));
    }

    public async Task<bool> RedeemAsync(string code, CancellationToken ct)
    {
        var clean = new string(code.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        if (clean.Length != Length) return false;
        await using var command = database.CreateCommand("delete from setup_code where hash = $1 and expires_at > now()");
        command.Parameters.AddWithValue(Hash(clean));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private static byte[] Hash(string code) => SHA256.HashData(Encoding.ASCII.GetBytes(code));
}
