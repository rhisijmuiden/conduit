using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Server.Access;
using Conduit.Server.Storage;
using Npgsql;

namespace Conduit.Server.Tests;

public class ConnectionStoreTests(Database db) : IClassFixture<Database>
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly Guid Group = Guid.NewGuid();
    private ConnectionStore Store => new(db.Source);

    [Fact]
    public async Task A_tree_comes_back_as_it_went_in()
    {
        await db.ResetAsync();
        Assert.Null(await Store.LoadAsync(Ct));

        var s = new Sample();
        s.App01.Rdp = new RdpOptions { Width = 1920, RedirectClipboard = false };
        s.Lab.Hosts.InsertRange(0, Enumerable.Range(0, 20).Select(i => new HostEntry { Name = $"n{20 - i}", Address = "192.0.2.1" }));
        foreach (var key in s.Doc.KnownHosts)
            key.AddedUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var shared = s.Shared();
        await Store.ImportAsync(shared, replace: false, Ct);

        var loaded = (await Store.LoadAsync(Ct))!;
        Assert.Equal(RemoteJson.Serialize(shared), RemoteJson.Serialize(loaded.Connections));
        Assert.Equal(1, loaded.Revision);
        await Store.PingAsync(Ct);
    }

    [Fact]
    public async Task An_import_keeps_rights_on_folders_that_still_exist()
    {
        await db.ResetAsync();
        var s = new Sample();
        await Store.ImportAsync(s.Shared(), false, Ct);
        var acme = new FolderGrant(s.Acme.Id, Group, AccessLevel.Edit);
        var lab = new FolderGrant(s.Lab.Id, Group, AccessLevel.Connect);
        await Store.GrantAsync(acme, Ct);
        await Store.GrantAsync(lab, Ct);

        s.Doc.Root.Folders.Remove(s.Lab);
        Assert.Equal([lab], await Store.ImportAsync(s.Shared(), false, Ct));

        var loaded = (await Store.LoadAsync(Ct))!;
        Assert.Equal([acme], loaded.Grants);
        Assert.Equal(4, loaded.Revision);
    }

    [Fact]
    public async Task Another_document_needs_replace_and_changes_nothing_without_it()
    {
        await db.ResetAsync();
        var first = new Sample();
        await Store.ImportAsync(first.Shared(), false, Ct);
        var other = new Sample();
        await Assert.ThrowsAsync<OtherDocumentException>(() => Store.ImportAsync(other.Shared(), false, Ct));
        Assert.Equal(first.Doc.DocumentId, (await Store.LoadAsync(Ct))!.Connections.DocumentId);

        await Store.ImportAsync(other.Shared(), replace: true, Ct);
        Assert.Equal(other.Doc.DocumentId, (await Store.LoadAsync(Ct))!.Connections.DocumentId);
    }

    [Fact]
    public async Task Grants_are_changed_and_revoked()
    {
        await db.ResetAsync();
        var s = new Sample();
        await Store.ImportAsync(s.Shared(), false, Ct);
        await Store.GrantAsync(new FolderGrant(s.Acme.Id, Group, AccessLevel.Connect), Ct);
        await Store.GrantAsync(new FolderGrant(s.Acme.Id, Group, AccessLevel.Manage), Ct);
        Assert.Equal(AccessLevel.Manage, Assert.Single((await Store.LoadAsync(Ct))!.Grants).Level);
        Assert.False(await Store.RevokeAsync(s.Lab.Id, Group, Ct));
        Assert.True(await Store.RevokeAsync(s.Acme.Id, Group, Ct));
        Assert.Empty((await Store.LoadAsync(Ct))!.Grants);
    }

    [Theory]
    [InlineData("""{"credentials":{"mode":"Custom","inline":{"username":"x"}}}""")]
    [InlineData("""{"gateway":{"credentials":{"password":"x"}}}""")]
    [InlineData("""{"a":[{"privateKeyPem":"x"}]}""")]
    [InlineData("""{"passphrase":"x"}""")]
    public async Task The_database_itself_refuses_a_secret(string settings)
    {
        await db.ResetAsync();
        await using var command = db.Source.CreateCommand("insert into folders (id, sort_order, name, settings) values (gen_random_uuid(), 0, 'x', $1::jsonb)");
        command.Parameters.Add(new NpgsqlParameter { Value = settings });
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [Fact]
    public async Task Migrations_can_run_again_and_refuse_a_newer_database()
    {
        await db.ResetAsync();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Migrator.MigrateAsync(db.Source, Ct)));

        await ExecuteAsync("insert into schema_version (version) values (9999)");
        try
        {
            await Assert.ThrowsAsync<SchemaException>(() => Migrator.MigrateAsync(db.Source, Ct));
        }
        finally
        {
            await ExecuteAsync("delete from schema_version where version = 9999");
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = db.Source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
