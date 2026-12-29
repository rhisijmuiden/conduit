using System.Text;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Serialization;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public sealed class GroupTests
{
    private readonly Sample _s = new();

    private ConnectionGroup AddGroup(string name, params HostEntry[] hosts)
    {
        var group = new ConnectionGroup { Name = name, HostIds = [.. hosts.Select(h => h.Id)] };
        _s.Doc.Groups.Add(group);
        return group;
    }

    private ConnectionDocument Export(ExportOptions? options = null) => MasterExport.CreateShareable(_s.Doc, options ?? new ExportOptions());

    /// <summary>A colleague's file, made from the export.</summary>
    private ConnectionDocument Colleague() => Cloner.Clone(Export());

    private static ConnectionDocument Read(string json) =>
        JsonSerializer.Deserialize(Encoding.UTF8.GetBytes(json), ConduitJsonContext.Default.ConnectionDocument)!;

    [Fact]
    public void File_from_before_groups_opens_without_groups()
    {
        var doc = Read("""{"schemaVersion":1,"root":{"name":"","hosts":[{"name":"a","address":"a"}]},"vault":[]}""");
        Assert.Empty(doc.Groups);
        Assert.Empty(doc.MasterGroupIds);
        Assert.Single(doc.Root.Hosts);
    }

    [Fact]
    public async Task Groups_survive_save_and_load()
    {
        var group = AddGroup("Webshop", _s.App01, _s.Dc01);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cdx");
        try
        {
            await ConnectionFile.SaveAsync(path, _s.Doc, "correct horse".ToCharArray(), TestContext.Current.CancellationToken);
            var loaded = Assert.Single((await ConnectionFile.LoadAsync(path, "correct horse".ToCharArray(), TestContext.Current.CancellationToken)).Groups);
            Assert.Equal((group.Id, "Webshop"), (loaded.Id, loaded.Name));
            Assert.Equal(group.HostIds, loaded.HostIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Damaged_groups_do_not_stop_a_file_from_opening()
    {
        AddGroup("Good", _s.Dc01);
        _s.Doc.Groups.Add(new ConnectionGroup { Name = "No list", HostIds = null! });
        _s.Doc.Groups.Add(null!);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cdx");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await ConnectionFile.SaveAsync(path, _s.Doc, "correct horse".ToCharArray(), ct);
            var loaded = await ConnectionFile.LoadAsync(path, "correct horse".ToCharArray(), ct);
            Assert.Equal("Good", loaded.Groups[0].Name);
            Assert.DoesNotContain(loaded.Groups, g => g?.HostIds is null);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Hosts_come_in_group_order_without_unknown_or_repeated_ids()
    {
        var group = AddGroup("Webshop", _s.App01, _s.Dc01, _s.App01);
        group.HostIds.Insert(0, Guid.NewGuid());
        Assert.Equal([_s.App01, _s.Dc01], _s.Doc.HostsOf(group));
    }

    [Fact]
    public void Deleted_hosts_leave_every_group()
    {
        var a = AddGroup("A", _s.App01, _s.Dc01);
        var b = AddGroup("B", _s.App01);
        _s.Doc.RemoveFromGroups(new HashSet<Guid> { _s.App01.Id });
        Assert.Equal([_s.Dc01.Id], a.HostIds);
        Assert.Empty(b.HostIds);
    }

    [Fact]
    public void Full_export_carries_groups()
    {
        var group = AddGroup("Webshop", _s.App01, _s.Lab01);
        var export = Export();
        Assert.Equal(group.HostIds, Assert.Single(export.Groups).HostIds);
        Assert.Equal([group.Id], export.MasterGroupIds);
        Assert.NotSame(group, export.Groups[0]);
    }

    [Fact]
    public void Partial_export_only_carries_what_is_shared()
    {
        var mixed = AddGroup("Mixed", _s.App01, _s.Lab01);
        AddGroup("Secret lab", _s.Lab01);
        var export = Export(new ExportOptions { FolderIds = new HashSet<Guid> { _s.Acme.Id } });
        var group = Assert.Single(export.Groups);
        Assert.Equal(mixed.Id, group.Id);
        Assert.Equal([_s.App01.Id], group.HostIds);
        Assert.Equal([mixed.Id], export.MasterGroupIds);
    }

    [Fact]
    public void Update_adds_changes_and_removes_master_groups()
    {
        var changed = AddGroup("Old name", _s.Dc01);
        AddGroup("Goes away", _s.Dc01);
        var local = Colleague();

        _s.Doc.Groups.RemoveAt(1);
        changed.Name = "New name";
        changed.HostIds = [_s.App01.Id, _s.Dc01.Id];
        var added = AddGroup("New", _s.Lnx01);
        MasterExport.UpdateFromMaster(local, Export());

        Assert.Equal(["New name", "New"], local.Groups.Select(g => g.Name));
        Assert.Equal([_s.App01.Id, _s.Dc01.Id], local.Groups[0].HostIds);
        Assert.Equal([changed.Id, added.Id], local.MasterGroupIds);
    }

    [Fact]
    public void Update_keeps_own_groups_and_own_hosts_in_master_groups()
    {
        var shared = AddGroup("Shared", _s.Dc01);
        var local = Colleague();
        var own = new HostEntry { Name = "mine", Address = "mine" };
        local.Root.Hosts.Add(own);
        local.Groups[0].HostIds.Add(own.Id);
        local.Groups[0].HostIds.Add(_s.Lnx01.Id);   // a master host: the master decides
        var ownGroup = new ConnectionGroup { Name = "My group", HostIds = [own.Id, _s.Web01.Id, _s.App01.Id] };
        local.Groups.Add(ownGroup);

        _s.Acme.Hosts.Remove(_s.Web01);
        MasterExport.UpdateFromMaster(local, Export());

        Assert.Equal([shared.Id, ownGroup.Id], local.Groups.Select(g => g.Id));
        Assert.Equal([_s.Dc01.Id, own.Id], local.Groups[0].HostIds);
        Assert.Equal([own.Id, _s.App01.Id], local.Groups[1].HostIds);
    }

    [Fact]
    public void Update_from_a_master_without_groups_keeps_own_groups()
    {
        var local = Colleague();
        local.Groups.Add(new ConnectionGroup { Name = "My group", HostIds = [_s.Dc01.Id] });
        MasterExport.UpdateFromMaster(local, Export());
        Assert.Equal([_s.Dc01.Id], Assert.Single(local.Groups).HostIds);
    }

    [Fact]
    public void Preview_lists_group_changes_and_leaves_the_file_alone()
    {
        var changed = AddGroup("Old name", _s.Dc01);
        var gone = AddGroup("Goes away", _s.Dc01);
        AddGroup("Same", _s.Dc01);
        var local = Colleague();
        _s.Doc.Groups.Remove(gone);
        changed.Name = "New name";
        changed.HostIds.Add(_s.App01.Id);
        AddGroup("New", _s.Lnx01);

        var preview = MasterExport.PreviewUpdate(local, Export());

        Assert.Equal(["Old name", "Goes away", "Same"], local.Groups.Select(g => g.Name));
        Assert.Empty(preview.Changes);
        Assert.Collection(preview.Groups,
            g =>
            {
                Assert.Equal((NodeChangeKind.Updated, "New name", "Old name"), (g.Kind, g.Name, g.OldName));
                Assert.Equal(["dc01"], g.Before);
                Assert.Equal(["dc01", "app01"], g.After);
            },
            g => Assert.Equal((NodeChangeKind.Added, "New"), (g.Kind, g.Name)),
            g => Assert.Equal((NodeChangeKind.Removed, "Goes away"), (g.Kind, g.Name)));
    }

    [Fact]
    public void Damaged_groups_in_a_master_are_refused()
    {
        AddGroup("A", _s.Dc01);
        var local = Colleague();
        Refused(m => m.Groups = null!);
        Refused(m => m.Groups.Add(null!));
        Refused(m => m.Groups[0].HostIds = null!);
        Refused(m => m.Groups.Add(new ConnectionGroup { Id = m.Groups[0].Id }));
        Refused(m => m.Groups[0].HostIds.AddRange(Enumerable.Range(0, MasterExport.MaxNodes).Select(_ => Guid.NewGuid())));
        Refused(m => m.Groups.AddRange(Enumerable.Range(0, MasterExport.MaxGroups).Select(_ => new ConnectionGroup())));

        void Refused(Action<ConnectionDocument> damage)
        {
            var master = Export();
            damage(master);
            Assert.Throws<CorruptFileException>(() => MasterExport.UpdateFromMaster(local, master));
        }
    }
}
