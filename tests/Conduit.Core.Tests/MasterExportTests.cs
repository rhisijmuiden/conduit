using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Sharing;

namespace Conduit.Core.Tests;

public class MasterExportTests
{
    private static IEnumerable<Credential> AllCredentials(ConnectionDocument doc) =>
        doc.Vault
            .Concat(doc.EnumerateFolders().Prepend(doc.Root).SelectMany(f => new[] { f.Credentials.Inline, f.Gateway.Credentials.Inline }))
            .Concat(doc.EnumerateHosts().SelectMany(x => new[] { x.Host.Credentials.Inline, x.Host.Gateway.Credentials.Inline }))
            .OfType<Credential>();

    [Fact]
    public void Export_strips_all_secrets_and_keeps_slots()
    {
        var s = new Sample();
        var export = MasterExport.CreateShareable(s.Doc, new ExportOptions());

        Assert.All(AllCredentials(export), c =>
        {
            Assert.Null(c.Password);
            Assert.Null(c.PrivateKeyPem);
            Assert.Null(c.Passphrase);
            Assert.Null(c.Username);
            Assert.True(c.IsEmptySlot);
        });
        var adm = export.FindVaultCredential(s.AdmAcme.Id)!;
        Assert.Equal("ADM Acme", adm.Name);
        Assert.NotNull(export.FindVaultCredential(s.SshKey.Id));

        Assert.Equal(s.Doc.DocumentId, export.MasterDocumentId);
        Assert.NotEqual(s.Doc.DocumentId, export.DocumentId);

        // Source untouched.
        Assert.Equal("s3cret!", s.AdmAcme.Password);
        Assert.Equal("inline-pw", s.Web01.Credentials.Inline!.Password);
    }

    [Fact]
    public void Export_keeps_usernames_only_when_asked()
    {
        var s = new Sample();
        var export = MasterExport.CreateShareable(s.Doc, new ExportOptions { IncludeUsernames = true });
        var adm = export.FindVaultCredential(s.AdmAcme.Id)!;
        Assert.Equal("adm-piet", adm.Username);
        Assert.Equal("ACME", adm.Domain);
        Assert.Null(adm.Password);
    }

    [Fact]
    public void Inline_credentials_become_empty_vault_slots()
    {
        var s = new Sample();
        var export = MasterExport.CreateShareable(s.Doc, new ExportOptions());
        var web = export.FindHost(s.Web01.Id)!;
        Assert.Equal(CredentialMode.Vault, web.Credentials.Mode);
        Assert.Null(web.Credentials.Inline);
        var slot = export.FindVaultCredential(web.Credentials.VaultId!.Value)!;
        Assert.Equal("web01 credential", slot.Name);
        Assert.True(slot.IsEmptySlot);

        // The colleague is prompted until he fills the slot.
        Assert.True(ConnectionResolver.Resolve(export, web.Id).Credentials.MustPrompt);
    }

    [Fact]
    public void Export_options_gateways_and_notes()
    {
        var s = new Sample();
        var export = MasterExport.CreateShareable(s.Doc, new ExportOptions { IncludeGateways = false, IncludeNotes = false });
        Assert.Equal(GatewayMode.Inherit, export.FindFolder(s.Acme.Id)!.Gateway.Mode);
        Assert.Null(export.FindFolder(s.Acme.Id)!.Gateway.Host);
        Assert.Null(export.FindFolder(s.Acme.Id)!.Notes);
        Assert.Null(export.FindHost(s.Dc01.Id)!.Notes);
    }

    [Fact]
    public void FolderIds_filter_keeps_only_selected_subtrees()
    {
        var s = new Sample();
        var export = MasterExport.CreateShareable(s.Doc, new ExportOptions { FolderIds = new HashSet<Guid> { s.Servers.Id } });

        Assert.NotNull(export.FindHost(s.App01.Id));
        Assert.Null(export.FindHost(s.Dc01.Id));
        Assert.Null(export.FindFolder(s.Lab.Id));
        Assert.NotNull(export.FindFolder(s.Acme.Id));   // kept as path, so inheritance still works
        Assert.Same(export.FindVaultCredential(s.AdmAcme.Id), ConnectionResolver.Resolve(export, s.App01.Id).Credentials.Credential);
        Assert.DoesNotContain(export.Vault, c => c.Id == s.SshKey.Id);   // unused slot dropped
    }

    [Fact]
    public void Partial_export_only_keeps_host_keys_of_exported_hosts()
    {
        var s = new Sample();
        var other = new HostEntry { Name = "lnx02", Address = "LNX02.lab.local", Protocol = Protocol.Ssh, Port = 2222 };
        s.Lab.Hosts.Add(other);
        s.Lab.Hosts.Add(new HostEntry { Name = "screen", Address = "screen.lab.local", Protocol = Protocol.Vnc });
        s.Doc.TrustHostKey("screen.lab.local", 5900, "vnc-x509", "d");
        s.Doc.TrustHostKey(s.Lnx01.Address, 22, "ssh-ed25519", "a");
        s.Doc.TrustHostKey(other.Address, 2222, "ssh-ed25519", "b");
        s.Doc.TrustHostKey("forgotten.example", 22, "ssh-ed25519", "c");

        var lab = MasterExport.CreateShareable(s.Doc, new ExportOptions { FolderIds = new HashSet<Guid> { s.Lab.Id } });
        Assert.Equal(["lnx02.lab.local", "screen.lab.local"], lab.KnownHosts.Select(k => k.Host).Order());

        Assert.Equal(4, MasterExport.CreateShareable(s.Doc, new ExportOptions()).KnownHosts.Count);
        Assert.Equal(4, s.Doc.KnownHosts.Count);
    }

    private static (Sample Source, ConnectionDocument Local) ColleagueWithOwnSecrets()
    {
        var s = new Sample();
        var local = MasterExport.CreateShareable(s.Doc, new ExportOptions());
        local.FindVaultCredential(s.AdmAcme.Id)!.Username = "adm-jan";
        local.FindVaultCredential(s.AdmAcme.Id)!.Password = "jan-pw";
        local.FindVaultCredential(local.FindHost(s.Web01.Id)!.Credentials.VaultId!.Value)!.Password = "jan-web";
        return (s, local);
    }

    [Fact]
    public void UpdateFromMaster_keeps_local_secrets_and_applies_changes()
    {
        var (s, local) = ColleagueWithOwnSecrets();

        // Master changes: rename dc01, add host, remove lab01, new vault slot.
        s.Dc01.Address = "dc01-new.acme.local";
        var newHost = new HostEntry { Name = "new01", Address = "new01" };
        s.Acme.Hosts.Add(newHost);
        s.Lab.Hosts.Remove(s.Lab01);
        var newSlot = new Credential { Name = "Backup admin", Password = "x" };
        s.Doc.Vault.Add(newSlot);
        s.AdmAcme.Name = "ADM Acme (renamed)";

        var master = MasterExport.CreateShareable(s.Doc, new ExportOptions());
        var result = MasterExport.UpdateFromMaster(local, master);

        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Updated);
        Assert.Equal(1, result.Removed);
        Assert.Equal(1, result.NewEmptySlots);   // "Backup admin"; web01's inline slot keeps its id

        Assert.Equal("dc01-new.acme.local", local.FindHost(s.Dc01.Id)!.Address);
        Assert.NotNull(local.FindHost(newHost.Id));
        Assert.Null(local.FindHost(s.Lab01.Id));

        var adm = local.FindVaultCredential(s.AdmAcme.Id)!;
        Assert.Equal("jan-pw", adm.Password);
        Assert.Equal("adm-jan", adm.Username);
        Assert.Equal("ADM Acme (renamed)", adm.Name);

        var web = local.FindHost(s.Web01.Id)!;
        Assert.Equal("jan-web", local.FindVaultCredential(web.Credentials.VaultId!.Value)!.Password);

        var added = local.FindVaultCredential(newSlot.Id)!;
        Assert.True(added.IsEmptySlot);
        Assert.Equal(s.Doc.DocumentId, local.MasterDocumentId);
    }

    [Fact]
    public void UpdateFromMaster_keeps_hosts_added_locally()
    {
        var (s, local) = ColleagueWithOwnSecrets();
        var mine = new HostEntry { Name = "my-lab", Address = "my-lab" };
        local.FindFolder(s.Lab.Id)!.Hosts.Add(mine);
        var myFolder = new Folder { Name = "Mine", Hosts = [new HostEntry { Name = "x", Address = "x" }] };
        local.Root.Folders.Add(myFolder);

        var result = MasterExport.UpdateFromMaster(local, MasterExport.CreateShareable(s.Doc, new ExportOptions()));

        Assert.Equal(0, result.Removed);
        Assert.Contains(local.FindFolder(s.Lab.Id)!.Hosts, h => h.Id == mine.Id);
        Assert.Single(local.FindFolder(myFolder.Id)!.Hosts);
    }

    [Fact]
    public void UpdateFromMaster_counts_a_node_as_updated_only_for_its_own_settings()
    {
        var (s, local) = ColleagueWithOwnSecrets();
        s.Servers.Hosts.Add(new HostEntry { Name = "child", Address = "child" });   // new child: Servers itself is unchanged
        s.Lab.Gateway.Port = 8443;                                                // Lab's own setting: updated
        s.Lnx01.Ssh.FontSize = 15;                                                // nested option: updated

        var result = MasterExport.UpdateFromMaster(local, MasterExport.CreateShareable(s.Doc, new ExportOptions()));

        Assert.Equal(1, result.Added);
        Assert.Equal(2, result.Updated);
        Assert.Equal(0, result.Removed);
        Assert.Equal(8443, local.FindFolder(s.Lab.Id)!.Gateway.Port);
        Assert.Equal(15, local.FindHost(s.Lnx01.Id)!.Ssh.FontSize);
    }

    [Fact]
    public void UpdateFromMaster_rejects_other_master()
    {
        var (_, local) = ColleagueWithOwnSecrets();
        var other = MasterExport.CreateShareable(new Sample().Doc, new ExportOptions());
        Assert.Throws<InvalidOperationException>(() => MasterExport.UpdateFromMaster(local, other));
    }
}
