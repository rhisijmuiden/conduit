using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Serialization;
using Conduit.Server.Access;
using Npgsql;
using NpgsqlTypes;

namespace Conduit.Server.Storage;

/// <param name="Revision">Goes up with every import and every change of the access rights.</param>
internal sealed record StoredConnections(RemoteConnections Connections, IReadOnlyList<FolderGrant> Grants, long Revision);

/// <summary>The server holds another document, and replacing it was not asked for.</summary>
internal sealed class OtherDocumentException() : Exception("The server already holds the connections of another file.");

internal interface IConnectionStore
{
    /// <summary>Throws when the database does not answer.</summary>
    Task PingAsync(CancellationToken ct);

    /// <summary>Everything, from one moment. Null before the first import.</summary>
    Task<StoredConnections?> LoadAsync(CancellationToken ct);
}

internal sealed class ConnectionStore(NpgsqlDataSource database) : IConnectionStore
{
    private const long WriteLockId = 0x434F4E44_00000002;   // "COND" 2

    public async Task PingAsync(CancellationToken ct)
    {
        await using var command = database.CreateCommand("select 1");
        await command.ExecuteScalarAsync(ct);
    }

    public async Task<StoredConnections?> LoadAsync(CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        // One snapshot for all queries: never half of an import.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        return await LoadAsync(connection, ct);
    }

    /// <summary>
    /// Replaces the tree. Access rights on folders that still exist stay; the others are returned.
    /// </summary>
    /// <exception cref="OtherDocumentException">Another document is stored and <paramref name="replace"/> is false.</exception>
    public async Task<IReadOnlyList<FolderGrant>> ImportAsync(RemoteConnections connections, bool replace, CancellationToken ct)
    {
        connections.EnsureNoSecrets();
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await BeginWriteAsync(connection, ct);

        await using (var query = new NpgsqlCommand("select document_id from metadata", connection))
        {
            if (await query.ExecuteScalarAsync(ct) is Guid stored && stored != connections.DocumentId && !replace)
                throw new OtherDocumentException();
        }

        var grants = await LoadGrantsAsync(connection, ct);
        await ExecuteAsync(connection, "delete from folders; delete from accounts; delete from known_hosts", ct);

        var folders = new List<(Folder Folder, Guid? ParentId, int Order)> { (connections.Root, null, 0) };
        for (var i = 0; i < folders.Count; i++)
            folders.AddRange(folders[i].Folder.Folders.Select((child, order) => (child, (Guid?)folders[i].Folder.Id, order)));
        var hosts = folders.SelectMany(f => f.Folder.Hosts.Select((host, order) => (Host: host, FolderId: f.Folder.Id, Order: order))).ToList();
        var accounts = connections.Accounts.DistinctBy(a => a.Id).ToList();   // the first one counts, as in a file
        var keys = connections.KnownHosts;

        await ExecuteAsync(connection, """
            insert into folders (id, parent_id, sort_order, name, settings)
            select * from unnest($1, $2, $3, $4, $5)
            """, ct,
            Array(folders.Select(f => f.Folder.Id)), Array(folders.Select(f => f.ParentId)), Array(folders.Select(f => f.Order)),
            Array(folders.Select(f => f.Folder.Name)), JsonArray(folders.Select(f => Settings(f.Folder))));
        await ExecuteAsync(connection, """
            insert into hosts (id, folder_id, sort_order, name, settings)
            select * from unnest($1, $2, $3, $4, $5)
            """, ct,
            Array(hosts.Select(h => h.Host.Id)), Array(hosts.Select(h => h.FolderId)), Array(hosts.Select(h => h.Order)),
            Array(hosts.Select(h => h.Host.Name)), JsonArray(hosts.Select(h => Settings(h.Host))));
        await ExecuteAsync(connection, """
            insert into accounts (id, sort_order, name, kind, username, domain)
            select * from unnest($1, $2, $3, $4, $5, $6)
            """, ct,
            Array(accounts.Select(a => a.Id)), Array(accounts.Select((_, i) => i)), Array(accounts.Select(a => a.Name ?? "")),
            Array(accounts.Select(a => a.Kind?.ToString())), Array(accounts.Select(a => a.Username)), Array(accounts.Select(a => a.Domain)));
        await ExecuteAsync(connection, """
            insert into known_hosts (sort_order, host, port, key_type, fingerprint, added_utc)
            select * from unnest($1, $2, $3, $4, $5, $6)
            """, ct,
            Array(keys.Select((_, i) => i)), Array(keys.Select(k => k.Host)), Array(keys.Select(k => k.Port)),
            Array(keys.Select(k => k.KeyType)), Array(keys.Select(k => k.Fingerprint)), Array(keys.Select(k => k.AddedUtc?.ToUniversalTime())));

        var folderIds = folders.Select(f => f.Folder.Id).ToHashSet();
        foreach (var grant in grants.Where(g => folderIds.Contains(g.FolderId)))
            await UpsertGrantAsync(connection, grant, ct);
        await ExecuteAsync(connection, """
            insert into metadata (document_id, revision) values ($1, 1)
            on conflict (only_row) do update set document_id = excluded.document_id, revision = metadata.revision + 1
            """, ct, new NpgsqlParameter { Value = connections.DocumentId });
        await transaction.CommitAsync(ct);
        return [.. grants.Where(g => !folderIds.Contains(g.FolderId))];
    }

    /// <summary>Gives the access, or changes the level that the group has on this folder.</summary>
    public async Task GrantAsync(FolderGrant grant, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await BeginWriteAsync(connection, ct);
        await UpsertGrantAsync(connection, grant, ct);
        await RaiseRevisionAsync(connection, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>False when the group had no access on this folder itself.</summary>
    public async Task<bool> RevokeAsync(Guid folderId, Guid groupId, CancellationToken ct)
    {
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await BeginWriteAsync(connection, ct);
        var removed = await ExecuteAsync(connection, "delete from folder_access where folder_id = $1 and group_id = $2", ct,
            new NpgsqlParameter { Value = folderId }, new NpgsqlParameter { Value = groupId });
        if (removed == 0)
            return false;
        await RaiseRevisionAsync(connection, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Changes wait for each other, so an import cannot lose a grant that is made at the same time.</summary>
    private static async Task<NpgsqlTransaction> BeginWriteAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct);
        await ExecuteAsync(connection, $"select pg_advisory_xact_lock({WriteLockId})", ct);
        return transaction;
    }

    private static Task<int> RaiseRevisionAsync(NpgsqlConnection connection, CancellationToken ct) =>
        ExecuteAsync(connection, "update metadata set revision = revision + 1", ct);

    private static Task<int> UpsertGrantAsync(NpgsqlConnection connection, FolderGrant grant, CancellationToken ct) =>
        ExecuteAsync(connection, """
            insert into folder_access (folder_id, group_id, level) values ($1, $2, $3)
            on conflict (folder_id, group_id) do update set level = excluded.level
            """, ct,
            new NpgsqlParameter { Value = grant.FolderId }, new NpgsqlParameter { Value = grant.GroupId },
            new NpgsqlParameter { Value = grant.Level.ToString() });

    private static async Task<StoredConnections?> LoadAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var metadata = await QueryAsync(connection, "select document_id, revision from metadata",
            r => (DocumentId: r.GetGuid(0), Revision: r.GetInt64(1)), ct);
        if (metadata.Count == 0)
            return null;

        var folders = await QueryAsync(connection, "select id, parent_id, name, settings from folders order by sort_order", r =>
        {
            var folder = JsonSerializer.Deserialize(r.GetString(3), ConduitJsonContext.Default.Folder)!;
            folder.Id = r.GetGuid(0);
            folder.Name = r.GetString(2);
            return (Folder: folder, ParentId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1));
        }, ct);
        var byId = folders.ToDictionary(f => f.Folder.Id, f => f.Folder);
        foreach (var (folder, parentId) in folders)
            if (parentId is { } id)
                byId[id].Folders.Add(folder);

        await QueryAsync(connection, "select id, folder_id, name, settings from hosts order by sort_order", r =>
        {
            var host = JsonSerializer.Deserialize(r.GetString(3), ConduitJsonContext.Default.HostEntry)!;
            host.Id = r.GetGuid(0);
            host.Name = r.GetString(2);
            byId[r.GetGuid(1)].Hosts.Add(host);
            return host;
        }, ct);

        var connections = new RemoteConnections
        {
            DocumentId = metadata[0].DocumentId,
            Root = folders.Single(f => f.ParentId is null).Folder,
            Accounts = await QueryAsync(connection, "select id, name, kind, username, domain from accounts order by sort_order", r => new RemoteAccount
            {
                Id = r.GetGuid(0),
                Name = r.GetString(1),
                Kind = Text(r, 2) is { } kind ? Enum.Parse<CredentialKind>(kind) : null,
                Username = Text(r, 3),
                Domain = Text(r, 4),
            }, ct),
            KnownHosts = await QueryAsync(connection, "select host, port, key_type, fingerprint, added_utc from known_hosts order by sort_order", r => new KnownHost
            {
                Host = r.GetString(0),
                Port = r.GetInt32(1),
                KeyType = r.GetString(2),
                Fingerprint = r.GetString(3),
                AddedUtc = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
            }, ct),
        };
        return new StoredConnections(connections, await LoadGrantsAsync(connection, ct), metadata[0].Revision);

        static string? Text(NpgsqlDataReader r, int column) => r.IsDBNull(column) ? null : r.GetString(column);
    }

    private static Task<List<FolderGrant>> LoadGrantsAsync(NpgsqlConnection connection, CancellationToken ct) =>
        QueryAsync(connection, "select folder_id, group_id, level from folder_access order by folder_id, group_id",
            r => new FolderGrant(r.GetGuid(0), r.GetGuid(1), Enum.Parse<AccessLevel>(r.GetString(2))), ct);

    /// <summary>The node's own settings: without what has a column, and without children.</summary>
    private static string Settings(Folder folder)
    {
        var own = new Folder { Credentials = folder.Credentials, Gateway = folder.Gateway, Notes = folder.Notes };
        return Settings(JsonSerializer.SerializeToNode(own, ConduitJsonContext.Default.Folder)!);
    }

    private static string Settings(HostEntry host) =>
        Settings(JsonSerializer.SerializeToNode(host, ConduitJsonContext.Default.HostEntry)!);

    private static string Settings(JsonNode node)
    {
        var json = node.AsObject();
        foreach (var name in new[] { "id", "name", "folders", "hosts" })
            json.Remove(name);
        return json.ToJsonString();
    }

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> read, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<T>();
        while (await reader.ReadAsync(ct))
            result.Add(read(reader));
        return result;
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct, params NpgsqlParameter[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlParameter Array<T>(IEnumerable<T> values) => new NpgsqlParameter<T[]> { TypedValue = [.. values] };

    private static NpgsqlParameter JsonArray(IEnumerable<string> values) =>
        new() { Value = values.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Jsonb };
}
