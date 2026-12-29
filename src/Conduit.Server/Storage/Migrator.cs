using System.Globalization;
using Npgsql;

namespace Conduit.Server.Storage;

/// <summary>The database does not fit this version of the server.</summary>
internal sealed class SchemaException(string message) : Exception(message);

/// <summary>Runs the embedded <c>Migrations/NNNN_name.sql</c> files that the database does not have yet.</summary>
internal static class Migrator
{
    private const long LockId = 0x434F4E44_00000001;   // "COND" 1

    public static async Task MigrateAsync(NpgsqlDataSource database, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        // One transaction: all or nothing, and the lock goes away with it. Two servers can start at the same time.
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await ExecuteAsync($"select pg_advisory_xact_lock({LockId})");
        await ExecuteAsync("create table if not exists schema_version (version integer primary key, applied_utc timestamptz not null default now())");

        await using var query = new NpgsqlCommand("select coalesce(max(version), 0) from schema_version", connection, transaction);
        var current = (int)(await query.ExecuteScalarAsync(ct))!;
        var scripts = Scripts();
        if (current > scripts[^1].Version)
            throw new SchemaException("The database was made by a newer version of the server. Update the server.");

        foreach (var (version, sql) in scripts.Where(s => s.Version > current))
        {
            await ExecuteAsync(sql);
            await ExecuteAsync($"insert into schema_version (version) values ({version})");
        }
        await transaction.CommitAsync(ct);

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static List<(int Version, string Sql)> Scripts()
    {
        const string prefix = "Migrations.";
        var assembly = typeof(Migrator).Assembly;
        return [.. assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(name =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                return (Version: int.Parse(name.AsSpan(prefix.Length, 4), CultureInfo.InvariantCulture), Sql: reader.ReadToEnd());
            })
            .OrderBy(s => s.Version)];
    }
}
