using Conduit.Server.Storage;
using Npgsql;

namespace Conduit.Server.Tests;

/// <summary>
/// A fresh database for one test class, on the PostgreSQL server in <c>CONDUIT_TEST_DB</c>. Without it the tests are
/// skipped, except when <c>CI_REQUIRE_DB=1</c>.
/// </summary>
public sealed class Database : IAsyncLifetime
{
    private readonly string? _server = Environment.GetEnvironmentVariable("CONDUIT_TEST_DB") is { Length: > 0 } s ? s : null;
    private readonly string _name = $"conduit_test_{Guid.NewGuid():N}";
    private NpgsqlDataSource? _source;

    public string ConnectionString { get; private set; } = "";
    public NpgsqlDataSource Source => _source!;

    public async ValueTask InitializeAsync()
    {
        if (_server is null) return;
        await OnServerAsync($"create database {_name}");
        ConnectionString = new NpgsqlConnectionStringBuilder(_server) { Database = _name }.ConnectionString;
        _source = NpgsqlDataSource.Create(ConnectionString);
        await Migrator.MigrateAsync(_source, CancellationToken.None);
    }

    /// <summary>First line of every test: skips without a server, and starts with empty tables.</summary>
    public async Task ResetAsync()
    {
        if (_server is null)
        {
            Assert.False(Environment.GetEnvironmentVariable("CI_REQUIRE_DB") == "1", "CI_REQUIRE_DB is 1, but CONDUIT_TEST_DB is not set.");
            Assert.Skip("Needs a PostgreSQL server: set CONDUIT_TEST_DB to its connection string.");
        }
        await using var command = Source.CreateCommand("truncate metadata, folders, hosts, accounts, known_hosts, folder_access");
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_source is null) return;
        await _source.DisposeAsync();
        await OnServerAsync($"drop database {_name} with (force)");
    }

    private async Task OnServerAsync(string sql)
    {
        await using var server = NpgsqlDataSource.Create(_server!);
        await using var command = server.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}
