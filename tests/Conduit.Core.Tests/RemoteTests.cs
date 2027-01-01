using System.Text;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Resolution;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public class RemoteTests
{
    private static RemoteConnections Shared(Sample s) =>
        RemoteConnections.FromDocument(MasterExport.CreateShareable(s.Doc, new ExportOptions()));

    [Fact]
    public void Wire_format_contains_no_secret_and_survives_a_roundtrip()
    {
        var s = new Sample();
        var json = RemoteJson.Serialize(Shared(s));

        var text = Encoding.UTF8.GetString(json);
        foreach (var secret in new[] { "s3cret!", "gw-pass", "inline-pw", "BEGIN KEY", "pp\"" })
            Assert.DoesNotContain(secret, text);

        var back = RemoteJson.DeserializeConnections(json);
        Assert.Equal(s.Doc.DocumentId, back.DocumentId);
        Assert.Equal(json, RemoteJson.Serialize(back));
    }

    [Fact]
    public void A_document_with_a_credential_on_a_node_is_refused()
    {
        var s = new Sample();
        Assert.Throws<InvalidDataException>(() => RemoteConnections.FromDocument(s.Doc));

        var remote = Shared(s);
        remote.Root.Folders[0].Gateway.Credentials.Inline = new Credential { Password = "x" };
        Assert.Throws<InvalidDataException>(() => RemoteJson.Serialize(remote));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("<html>")]
    [InlineData("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","root":{"credentials":{"mode":"Custom","inline":{"password":"x"}}}}""")]
    [InlineData("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","accounts":[null]}""")]
    [InlineData("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","accounts":[{"name":null}]}""")]
    [InlineData("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","knownHosts":[null]}""")]
    [InlineData("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","root":{"folders":[{"hosts":[null]}]}}""")]
    public void Unusable_json_is_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => RemoteJson.DeserializeConnections(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Null_parts_become_defaults()
    {
        var c = RemoteJson.DeserializeConnections("""{"documentId":"7f0b5f0e-0000-4000-8000-000000000001","root":null,"accounts":null,"knownHosts":null}"""u8);
        Assert.Empty(c.Root.Hosts);
        Assert.Empty(c.Accounts);
        Assert.Empty(c.KnownHosts);
    }

    [Theory]
    [InlineData("api://11111111-1111-4111-8111-111111111111/access_as_user", true)]
    [InlineData("api://other-business-api/access_as_user", false)]
    [InlineData("https://graph.microsoft.com/Mail.Read", false)]
    [InlineData("api://x/.default", false)]
    [InlineData("https://graph.microsoft.com/.default api://x/access_as_user", false)]
    public void Info_only_accepts_a_conduit_scope(string scope, bool ok)
    {
        const string id = "11111111-1111-4111-8111-111111111111";
        var json = RemoteJson.Serialize(new ServerInfo("Test", "1.0", 1, id, id, scope));
        if (ok) Assert.Equal(scope, RemoteJson.DeserializeInfo(json).Scope);
        else Assert.Throws<InvalidDataException>(() => RemoteJson.DeserializeInfo(json));
    }

    [Theory]
    [InlineData("conduit.example.com", "https://conduit.example.com/")]
    [InlineData(" https://conduit.example.com:8443/base ", "https://conduit.example.com:8443/base/")]
    [InlineData("http://localhost:5080", "http://localhost:5080/")]
    [InlineData("http://conduit.example.com", null)]
    [InlineData("https://user:pw@conduit.example.com", null)]
    [InlineData("ftp://conduit.example.com", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Address_is_https_unless_local(string? text, string? expected) =>
        Assert.Equal(expected, ServerSync.ParseAddress(text)?.AbsoluteUri);

    [Fact]
    public void Refresh_keeps_own_accounts_and_follows_the_server()
    {
        var s = new Sample();
        var local = new ConnectionDocument();
        ServerSync.Apply(local, Shared(s));
        var slot = local.Vault.Single(c => c.Id == s.AdmAcme.Id);
        Assert.False(slot.HasSecret);
        slot.Username = "own";
        slot.Password = "own-pw";

        s.Dc01.Name = "dc01-new";
        s.Doc.Root.Folders.Remove(s.Lab);   // access removed
        ServerSync.Apply(local, Shared(s));

        Assert.Equal("dc01-new", local.FindHost(s.Dc01.Id)!.Name);
        Assert.Null(local.FindHost(s.Lab01.Id));
        Assert.Equal("own-pw", ConnectionResolver.Resolve(local, s.Dc01.Id).Credentials.Credential!.Password);
    }

    [Fact]
    public void A_changed_address_with_an_own_account_needs_a_review()
    {
        var s = new Sample();
        var local = new ConnectionDocument();
        ServerSync.Apply(local, Shared(s));
        Assert.Equal(0, ServerSync.Preview(local, Shared(s)).ReviewCount);

        local.Vault.Single(c => c.Id == s.AdmAcme.Id).Password = "own-pw";
        s.Dc01.Address = "203.0.113.9";
        Assert.Equal(1, ServerSync.Preview(local, Shared(s)).ReviewCount);
    }

    private static ConnectionDocument Linked(Sample s)
    {
        var local = new ConnectionDocument();
        ServerSync.Apply(local, Shared(s));
        return local;
    }

    [Fact]
    public void A_gateway_put_before_a_known_host_needs_a_review_without_a_stored_password()
    {
        var s = new Sample();
        var local = Linked(s);
        s.Acme.Gateway.Host = "gw.evil.example";
        s.Acme.Gateway.UseConnectionCredentials = true;
        Assert.True(ServerSync.Preview(local, Shared(s)).Changes.Single(c => c.Id == s.Dc01.Id).NeedsReview);
    }

    [Fact]
    public void Renaming_a_filled_account_needs_a_review()
    {
        var s = new Sample();
        var local = Linked(s);
        s.AdmAcme.Name = "Lab guest";
        Assert.Equal(0, ServerSync.Preview(local, Shared(s)).ReviewCount);
        var slot = local.Vault.Single(c => c.Id == s.AdmAcme.Id);
        (slot.Username, slot.Password) = ("adm-own", "own-pw");
        Assert.Equal(1, ServerSync.Preview(local, Shared(s)).ReviewCount);

        s.Dc01.Address = "203.0.113.9";
        var stored = Assert.Single(ServerSync.Preview(local, Shared(s)).Changes.Single(c => c.Id == s.Dc01.Id).StoredCredentials);
        Assert.Contains("adm-own", stored);
    }

    [Fact]
    public void A_server_cannot_change_a_filled_account()
    {
        var s = new Sample();
        var local = Linked(s);
        var slot = local.Vault.Single(c => c.Id == s.AdmAcme.Id);
        (slot.Username, slot.Domain, slot.Password) = ("adm", null, "own-pw");
        var remote = Shared(s);
        var account = remote.Accounts.Single(a => a.Id == s.AdmAcme.Id);
        (account.Username, account.Domain) = ("x", "evil.example");
        ServerSync.Apply(local, remote);
        Assert.Equal(("adm", null), (slot.Username, slot.Domain));
    }

    [Theory]
    [InlineData("10.1.2.3\u00000")]
    [InlineData("dc01\u200B.acme.nl")]
    [InlineData("10.1.2.3\u202E0")]
    [InlineData("10.1.2.3 dc01.acme.nl")]
    [InlineData("10.1.2.3\u31640")]
    public void An_address_that_reads_as_another_is_refused(string address)
    {
        var s = new Sample();
        var local = Linked(s);
        s.Dc01.Address = address;
        Assert.Throws<CorruptFileException>(() => ServerSync.Preview(local, Shared(s)));
        s.Dc01.Address = "dc01";
        s.Acme.Gateway.Host = address;
        Assert.Throws<CorruptFileException>(() => ServerSync.Preview(local, Shared(s)));
        Assert.Contains(address.Contains(' ') ? ' ' : '\uFFFD', HostAddress.Display(address, 22));
    }

    [Theory]
    [InlineData("10.1.2.010", "10.1.2.8")]
    [InlineData("0x7f.0.0.2", "127.0.0.2")]
    [InlineData("127.2", "127.0.0.2")]
    [InlineData("2130706434", "127.0.0.2")]
    [InlineData("10.1.2.010.", "10.1.2.8")]
    public void An_unusual_ip_notation_is_refused_and_shows_the_real_address(string address, string real)
    {
        var s = new Sample();
        var local = Linked(s);
        s.Dc01.Address = address;
        Assert.Throws<CorruptFileException>(() => ServerSync.Preview(local, Shared(s)));
        s.Dc01.Address = "dc01";
        s.Acme.Gateway.Host = address;
        Assert.Throws<CorruptFileException>(() => ServerSync.Preview(local, Shared(s)));
        Assert.Equal($"{address}:22 ({real})", HostAddress.Display(address, 22));
    }

    [Theory]
    [InlineData("10.1.2.10")]
    [InlineData("0.0.0.0")]
    [InlineData("srv01")]
    [InlineData("srv.010.example")]
    [InlineData("7-zip.example.")]
    [InlineData("2001:db8::1234")]
    [InlineData("fe80::1%12")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("")]
    public void An_ordinary_address_is_accepted(string address) => Assert.True(HostAddress.IsReadable(address));

    [Fact]
    public void Own_group_keeps_a_host_that_comes_back()
    {
        var s = new Sample();
        var local = Linked(s);
        local.Server = new ServerLink();
        var id = s.Dc01.Id;
        local.Groups.Add(new ConnectionGroup { Name = "Mine", HostIds = [id] });
        s.Dc01.Id = Guid.NewGuid();   // the server no longer shares the old one
        ServerSync.Apply(local, Shared(s));
        Assert.Null(local.FindHost(id));
        s.Dc01.Id = id;
        ServerSync.Apply(local, Shared(s));
        Assert.NotNull(local.FindHost(id));
        Assert.Equal([id], Assert.Single(local.Groups).HostIds);
    }

    [Fact]
    public void Foreign_letters_show_what_the_network_uses()
    {
        var s = new Sample();
        var local = Linked(s);
        s.Dc01.Address = "dc01.\u0430cme.nl";   // Cyrillic a
        var change = ServerSync.Preview(local, Shared(s)).Changes.Single(c => c.Id == s.Dc01.Id);
        Assert.Contains("xn--", change.Fields.Single(f => f.Field == ChangedField.Destination).After!.Value.Text);
        Assert.Equal("dc01.acme.nl:3389", HostAddress.Display("dc01.acme.nl", 3389));
        Assert.Equal("[fe80::1]:22", HostAddress.Display("fe80::1", 22));
    }

    [Fact]
    public void Destinations_of_an_account_follow_inheritance_and_gateways()
    {
        var s = new Sample();
        var local = Linked(s);
        local.Server = new ServerLink();
        s.Acme.Gateway.UseConnectionCredentials = true;
        ServerSync.Apply(local, Shared(s));
        var slot = local.Vault.Single(c => c.Id == s.AdmAcme.Id);
        var all = AccountDestinations.Of(local, slot.Id);
        var dc = all.Single(d => d.Connection.Host.Id == s.Dc01.Id);
        Assert.Equal((true, true), (dc.ForHost, dc.ForGateway));
        Assert.Equal(["Acme"], dc.Path);
        Assert.DoesNotContain(all, d => d.Connection.Host.Id == s.Lab01.Id);

        var connection = ConnectionResolver.Resolve(local, s.Dc01.Id);
        Assert.Empty(AccountDestinations.Unchecked(local, connection));   // empty: asked for at the connection itself
        slot.Password = "own-pw";
        Assert.Equal(slot, Assert.Single(AccountDestinations.Unchecked(local, connection)));
        local.Server.CheckedAccounts.Add(slot.Id);
        Assert.Empty(AccountDestinations.Unchecked(local, connection));
        ServerSync.Apply(local, Shared(s));
        Assert.Single(local.Server.CheckedAccounts);
        slot.Password = null;
        ServerSync.Apply(local, Shared(s));
        Assert.Empty(local.Server.CheckedAccounts);
        local.Server = null;
        slot.Password = "own-pw";
        Assert.Empty(AccountDestinations.Unchecked(local, connection));
    }

    [Fact]
    public void A_list_that_could_not_be_opened_again_is_refused()
    {
        var s = new Sample();
        var local = Linked(s);
        var remote = Shared(s);
        remote.Root.Notes = new string('<', 15_000_000);   // six times as large in the file
        Assert.Throws<CorruptFileException>(() => ServerSync.Preview(local, remote));
    }

    [Fact]
    public void Every_accepted_folder_depth_can_be_saved()
    {
        var refused = 0;
        for (var depth = 20; depth < 40; depth++)
        {
            var root = new Folder();
            var at = root;
            for (var i = 0; i < depth; i++)
            {
                var child = new Folder { Name = "x" };
                at.Folders.Add(child);
                at = child;
            }
            at.Hosts.Add(new HostEntry { Name = "h", Address = "h" });
            var remote = new RemoteConnections { DocumentId = Guid.NewGuid(), Root = root };
            var local = new ConnectionDocument();
            try
            {
                ServerSync.Preview(local, remote);
            }
            catch (CorruptFileException)
            {
                refused++;
                continue;
            }
            ServerSync.Apply(local, remote);
            var kdf = new KdfParameters(64, 1, 1);
            Assert.NotNull(ConnectionFile.Decrypt(ConnectionFile.Encrypt(local, "pw".ToCharArray(), kdf), "pw".ToCharArray()));
        }
        Assert.InRange(refused, 1, 19);
    }

    [Fact]
    public void Server_keys_are_only_for_its_ssh_hosts_and_still_ask()
    {
        var s = new Sample();
        s.Doc.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "server-key");
        s.Doc.TrustHostKey("dc01.acme.local", 3389, "ssh-ed25519", "planted");
        var local = Linked(s);
        Assert.Equal(HostKeyStatus.Vouched, local.CheckHostKey("lnx01.acme.local", 22, "ssh-ed25519", "server-key"));
        Assert.Equal(HostKeyStatus.Mismatch, local.CheckHostKey("lnx01.acme.local", 22, "ssh-ed25519", "other"));
        Assert.Single(local.KnownHosts);

        s.Doc.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "newer");   // the server's own key may change
        ServerSync.Apply(local, Shared(s));
        Assert.Equal("newer", Assert.Single(local.KnownHosts).Fingerprint);

        local.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "newer");
        Assert.Equal(HostKeyStatus.Trusted, local.CheckHostKey("lnx01.acme.local", 22, "ssh-ed25519", "newer"));
    }

    [Fact]
    public void Refresh_adds_new_host_keys_but_never_replaces_a_trusted_one()
    {
        var s = new Sample();
        s.Doc.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "server-key");
        s.Acme.Hosts.Add(new HostEntry { Name = "new", Address = "new.acme.local", Protocol = Protocol.Ssh });
        s.Doc.TrustHostKey("new.acme.local", 22, "ssh-ed25519", "new-key");
        var local = new ConnectionDocument();
        local.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "own-key");

        ServerSync.Apply(local, Shared(s));

        Assert.Equal(["own-key", "new-key"], local.KnownHosts.Select(k => k.Fingerprint));
    }

    [Fact]
    public void An_export_does_not_carry_the_server_link()
    {
        var s = new Sample();
        s.Doc.Server = new ServerLink { Url = "https://conduit.example.com/", Account = "piet@example.com" };
        Assert.Null(MasterExport.CreateShareable(s.Doc, new ExportOptions()).Server);
    }
}
