using System.Text;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Resolution;
using Conduit.Core.Sharing;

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
    [InlineData("https://graph.microsoft.com/Mail.Read", false)]
    [InlineData("api://x/.default", false)]
    [InlineData("https://graph.microsoft.com/.default api://x/access_as_user", false)]
    public void Info_only_accepts_a_conduit_scope(string scope, bool ok)
    {
        var id = Guid.NewGuid().ToString();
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

    [Fact]
    public void Refresh_adds_new_host_keys_but_never_replaces_a_trusted_one()
    {
        var s = new Sample();
        s.Doc.TrustHostKey("lnx01.acme.local", 22, "ssh-ed25519", "server-key");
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
