using Conduit.Core.Model;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

/// <summary>The overview before "update from master": what would change, and where stored credentials would go.</summary>
public class UpdatePreviewTests
{
    private readonly Sample _s = new();
    private readonly ConnectionDocument _local;

    public UpdatePreviewTests()
    {
        _local = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        var adm = _local.FindVaultCredential(_s.AdmAcme.Id)!;
        adm.Username = "adm-jan";
        adm.Password = "jan-pw";
    }

    private UpdatePreview Preview() =>
        MasterExport.PreviewUpdate(_local, MasterExport.CreateShareable(_s.Doc, new ExportOptions()));

    private static NodeChange Of(UpdatePreview p, Guid id) => Assert.Single(p.Changes, c => c.Id == id);

    private static FieldChange Field(NodeChange c, ChangedField f) => Assert.Single(c.Fields, x => x.Field == f);

    [Fact]
    public void Same_master_shows_no_changes()
    {
        var p = Preview();
        Assert.Empty(p.Changes);
        Assert.Equal(new MergeResult(0, 0, 0, 0), p.Totals);
    }

    [Fact]
    public void Preview_does_not_touch_the_local_document()
    {
        _s.Dc01.Address = "203.0.113.9";
        Preview();
        Assert.Equal("dc01.acme.local", _local.FindHost(_s.Dc01.Id)!.Address);
        Assert.Equal("jan-pw", _local.FindVaultCredential(_s.AdmAcme.Id)!.Password);
    }

    [Fact]
    public void Changed_address_with_a_stored_password_needs_review()
    {
        _s.Dc01.Address = "203.0.113.9";
        _s.Lab01.Address = "lab01-new";   // no stored credential: the one the user types would go there
        var p = Preview();

        Assert.Equal(2, p.ReviewCount);
        var dc = Of(p, _s.Dc01.Id);
        Assert.Equal(["ADM Acme (adm-jan)"], dc.StoredCredentials);
        Assert.Equal(["Acme"], dc.Path);
        Assert.Equal(new FieldChange(ChangedField.Destination, ChangeValue.Of("dc01.acme.local:3389"), ChangeValue.Of("203.0.113.9:3389")),
            Assert.Single(dc.Fields));
        Assert.True(Of(p, _s.Lab01.Id).NeedsReview);
        Assert.Empty(Of(p, _s.Lab01.Id).StoredCredentials);
    }

    [Fact]
    public void Folder_gateway_change_shows_on_every_host_it_affects()
    {
        _s.Acme.Gateway.Host = "rdg.evil.example";
        var p = Preview();

        var app = Of(p, _s.App01.Id);   // in a subfolder, own settings unchanged
        Assert.Equal(NodeChangeKind.Affected, app.Kind);
        Assert.True(app.NeedsReview);
        Assert.Equal(ChangeValue.Of("rdg.evil.example:443"), Field(app, ChangedField.Gateway).After);
        Assert.Equal(NodeChangeKind.Updated, Of(p, _s.Acme.Id).Kind);
        Assert.DoesNotContain(p.Changes, c => c.Id == _s.Lnx01.Id);   // SSH does not use the gateway
    }

    [Fact]
    public void Gateway_that_starts_using_the_connection_credentials_needs_review()
    {
        _s.Acme.Gateway.UseConnectionCredentials = true;
        var dc = Of(Preview(), _s.Dc01.Id);
        Assert.True(dc.NeedsReview);
        Assert.Equal(ChangeValue.Of("ADM Acme"), Field(dc, ChangedField.GatewayCredential).After);
    }

    [Fact]
    public void New_host_that_gets_a_stored_password_needs_review()
    {
        // Removing a host and adding it again under a new id must not avoid the check.
        _s.Acme.Hosts.Remove(_s.Dc01);
        var again = new HostEntry { Name = "dc01", Address = "203.0.113.9" };
        _s.Acme.Hosts.Add(again);
        var p = Preview();

        Assert.True(Of(p, again.Id).NeedsReview);
        Assert.Equal(NodeChangeKind.Added, Of(p, again.Id).Kind);
        Assert.Equal(NodeChangeKind.Removed, Of(p, _s.Dc01.Id).Kind);
        Assert.False(Of(p, _s.Dc01.Id).NeedsReview);
    }

    [Fact]
    public void Protocol_credential_and_folder_changes_need_review()
    {
        _s.Lnx01.Protocol = Protocol.Vnc;
        _s.Web01.Credentials = new CredentialRef();   // now inherits ADM Acme
        _s.Acme.Hosts.Remove(_s.App01);
        var p = Preview();
        Assert.True(Of(p, _s.Lnx01.Id).NeedsReview);
        Assert.True(Of(p, _s.Web01.Id).NeedsReview);

        // Moving a host to a folder with other credentials.
        _s.Lab.Hosts.Remove(_s.Lab01);
        _s.Acme.Hosts.Add(_s.Lab01);
        var lab = Of(Preview(), _s.Lab01.Id);
        Assert.True(lab.NeedsReview);
        Assert.Contains(lab.Fields, f => f.Field == ChangedField.Folder);
    }

    [Fact]
    public void Sharing_local_drives_needs_review_without_a_stored_password()
    {
        _s.Web01.Rdp.RedirectDrives = true;
        var web = Of(Preview(), _s.Web01.Id);
        Assert.True(web.NeedsReview);
        Assert.Empty(web.StoredCredentials);
    }

    [Fact]
    public void Slots_are_named_like_in_the_users_own_file()
    {
        _s.AdmAcme.Name = "Harmless";
        _s.Dc01.Address = "203.0.113.9";
        Assert.Equal(["ADM Acme (adm-jan)"], Of(Preview(), _s.Dc01.Id).StoredCredentials);
    }

    [Fact]
    public void Harmless_change_is_listed_without_review()
    {
        _s.Dc01.Notes = "new note";
        var p = Preview();
        var dc = Assert.Single(p.Changes);
        Assert.False(dc.NeedsReview);
        Assert.Equal(ChangedField.Other, Assert.Single(dc.Fields).Field);
        Assert.Equal(1, p.Totals.Updated);
    }

    [Fact]
    public void Locally_added_host_is_checked_when_its_folder_changes()
    {
        var mine = new HostEntry { Name = "mine", Address = "mine.acme.local" };
        _local.FindFolder(_s.Acme.Id)!.Hosts.Add(mine);
        _s.Acme.Gateway.Host = "rdg.evil.example";
        Assert.True(Of(Preview(), mine.Id).NeedsReview);
    }

    [Fact]
    public void First_import_into_an_own_file_needs_no_review()
    {
        var own = new ConnectionDocument();
        var p = MasterExport.PreviewUpdate(own, MasterExport.CreateShareable(_s.Doc, new ExportOptions()));
        Assert.Equal(0, p.ReviewCount);
        Assert.Equal(8, p.Changes.Count);
        Assert.All(p.Changes, c => Assert.Equal(NodeChangeKind.Added, c.Kind));
    }

    [Fact]
    public void Host_moved_out_of_a_local_folder_is_not_kept_twice()
    {
        // The user's own source file: it has no MasterNodeIds, so folder X counts as local-only.
        var srv = new HostEntry { Name = "srv", Address = "good.example" };
        var x = new Folder { Name = "X", Hosts = [srv, new HostEntry { Name = "mine", Address = "mine" }] };
        _s.Acme.Folders.Add(x);
        var master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        var folder = master.FindFolder(_s.Acme.Id)!;
        folder.Folders.RemoveAll(f => f.Id == x.Id);
        folder.Folders.Add(new Folder { Name = "Q", Hosts = [new HostEntry { Id = srv.Id, Name = "srv", Address = "203.0.113.9" }] });

        var change = Of(MasterExport.PreviewUpdate(_s.Doc, master), srv.Id);
        Assert.True(change.NeedsReview);
        Assert.Equal(ChangeValue.Of("203.0.113.9:3389"), Field(change, ChangedField.Destination).After);

        MasterExport.UpdateFromMaster(_s.Doc, master);
        Assert.Single(_s.Doc.EnumerateHosts(), h => h.Host.Id == srv.Id);
        Assert.Equal("mine", Assert.Single(_s.Doc.FindFolder(x.Id)!.Hosts).Name);
    }

    [Fact]
    public void Id_reused_for_another_kind_of_node_is_refused()
    {
        var master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        master.FindFolder(_s.Acme.Id)!.Hosts.RemoveAll(h => h.Id == _s.Dc01.Id);
        master.Root.Folders.Add(new Folder { Id = _s.Dc01.Id, Name = "dc01" });
        Assert.Throws<CorruptFileException>(() => MasterExport.PreviewUpdate(_local, master));
    }

    [Fact]
    public void Renamed_credential_gateway_bypass_and_clipboard_are_named()
    {
        _s.AdmAcme.Name = "Lab test";
        _s.Acme.Gateway.BypassForLocal = false;
        _s.App01.Rdp.RedirectClipboard = false;
        var p = Preview();
        Assert.Equal(new CredentialRename(_s.AdmAcme.Id, "ADM Acme", "Lab test", NeedsReview: true), Assert.Single(p.RenamedCredentials));
        Assert.Equal(ChangeValueKind.Off, Field(Of(p, _s.Dc01.Id), ChangedField.GatewayBypass).After!.Value.Kind);
        Assert.Equal(ChangeValueKind.Off, Field(Of(p, _s.App01.Id), ChangedField.Clipboard).After!.Value.Kind);
    }

    [Fact]
    public void Vnc_clipboard_is_named()
    {
        var vnc = new HostEntry { Name = "screen", Address = "screen", Protocol = Protocol.Vnc };
        _s.Acme.Hosts.Add(vnc);
        MasterExport.UpdateFromMaster(_local, MasterExport.CreateShareable(_s.Doc, new ExportOptions()));
        vnc.Vnc.ShareClipboard = false;
        Assert.Equal(ChangeValueKind.Off, Field(Of(Preview(), vnc.Id), ChangedField.Clipboard).After!.Value.Kind);
    }

    [Fact]
    public void Large_update_stays_fast()
    {
        var folder = _s.Doc.Root.Folders[0];
        for (var i = 0; i < 20_000; i++) folder.Hosts.Add(new HostEntry { Name = $"h{i}", Address = $"h{i}" });
        var master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(20_000, MasterExport.PreviewUpdate(_local, master).Totals.Added);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Crafted_master_files_are_refused()
    {
        var master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        master.FindFolder(_s.Lab.Id)!.Hosts.Add(new HostEntry { Id = _s.Dc01.Id, Name = "twin", Address = "203.0.113.9" });
        Assert.Throws<CorruptFileException>(() => MasterExport.PreviewUpdate(_local, master));
        Assert.Throws<CorruptFileException>(() => MasterExport.UpdateFromMaster(_local, master));

        master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        master.FindHost(_s.Dc01.Id)!.Credentials.Mode = (CredentialMode)42;
        Assert.Throws<CorruptFileException>(() => MasterExport.PreviewUpdate(_local, master));

        master = MasterExport.CreateShareable(_s.Doc, new ExportOptions());
        master.Root.Hosts.Add(null!);
        Assert.Throws<CorruptFileException>(() => MasterExport.PreviewUpdate(_local, master));
    }
}
