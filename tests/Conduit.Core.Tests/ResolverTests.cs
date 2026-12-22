using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.Core.Tests;

public class ResolverTests
{
    [Fact]
    public void Host_inherits_folder_vault_credential()
    {
        var s = new Sample();
        var r = ConnectionResolver.Resolve(s.Doc, s.Dc01.Id);
        Assert.Same(s.AdmAcme, r.Credentials.Credential);
        Assert.False(r.Credentials.MustPrompt);
        Assert.Equal(s.Acme.Id, r.Credentials.SourceFolderId);
    }

    [Fact]
    public void Inheritance_walks_multiple_levels()
    {
        var s = new Sample();
        var r = ConnectionResolver.Resolve(s.Doc, s.App01.Id);
        Assert.Same(s.AdmAcme, r.Credentials.Credential);
        Assert.Equal(s.Acme.Id, r.Credentials.SourceFolderId);
        Assert.Equal(3390, r.Port);
    }

    [Fact]
    public void Host_override_wins()
    {
        var s = new Sample();
        var r = ConnectionResolver.Resolve(s.Doc, s.Web01.Id);
        Assert.Equal("local-admin", r.Credentials.Credential!.Username);
        Assert.False(r.Credentials.MustPrompt);
        Assert.Null(r.Credentials.SourceFolderId);

        s.Dc01.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = s.GwAcme.Id };
        Assert.Same(s.GwAcme, ConnectionResolver.Resolve(s.Doc, s.Dc01.Id).Credentials.Credential);
    }

    [Fact]
    public void Root_inherit_means_prompt()
    {
        var s = new Sample();
        var r = ConnectionResolver.Resolve(s.Doc, s.Lab01.Id);
        Assert.True(r.Credentials.MustPrompt);
        Assert.Null(r.Credentials.Credential);
    }

    [Fact]
    public void Ask_and_empty_slot_mean_prompt()
    {
        var s = new Sample();
        s.Dc01.Credentials = new CredentialRef { Mode = CredentialMode.Ask };
        Assert.True(ConnectionResolver.Resolve(s.Doc, s.Dc01.Id).Credentials.MustPrompt);

        s.AdmAcme.Password = null;
        var r = ConnectionResolver.Resolve(s.Doc, s.App01.Id);
        Assert.True(r.Credentials.MustPrompt);
        Assert.Same(s.AdmAcme, r.Credentials.Credential);   // username can be prefilled
    }

    [Fact]
    public void Gateway_inherited_from_folder()
    {
        var s = new Sample();
        var g = ConnectionResolver.Resolve(s.Doc, s.App01.Id).Gateway;
        Assert.True(g.Enabled);
        Assert.Equal("gw.acme.local", g.Host);
        Assert.Equal(443, g.Port);
        Assert.Same(s.GwAcme, g.Credentials!.Credential);
        Assert.Equal(s.Acme.Id, g.SourceFolderId);
    }

    [Fact]
    public void Gateway_off_on_host_and_root_default_off()
    {
        var s = new Sample();
        s.Dc01.Gateway = new GatewaySettings { Mode = GatewayMode.Off };
        Assert.False(ConnectionResolver.Resolve(s.Doc, s.Dc01.Id).Gateway.Enabled);

        s.Lab.Gateway = new GatewaySettings();   // inherit up to root => off
        Assert.False(ConnectionResolver.Resolve(s.Doc, s.Lab01.Id).Gateway.Enabled);
    }

    [Fact]
    public void Gateway_on_at_host_level()
    {
        var s = new Sample();
        var host = new HostEntry
        {
            Name = "ext", Address = "ext",
            Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "gw2", Port = 8443, Credentials = new CredentialRef { Mode = CredentialMode.Ask } },
        };
        s.Lab.Hosts.Add(host);
        var g = ConnectionResolver.Resolve(s.Doc, host.Id).Gateway;
        Assert.True(g.Enabled);
        Assert.Equal(("gw2", 8443), (g.Host, g.Port));
        Assert.Null(g.SourceFolderId);
        Assert.True(g.Credentials!.MustPrompt);
    }

    [Fact]
    public void Gateway_UseConnectionCredentials()
    {
        var s = new Sample();
        s.Acme.Gateway.UseConnectionCredentials = true;
        var r = ConnectionResolver.Resolve(s.Doc, s.Web01.Id);
        Assert.Same(r.Credentials, r.Gateway.Credentials);
        Assert.Equal("local-admin", r.Gateway.Credentials!.Credential!.Username);
    }

    [Fact]
    public void Gateway_credentials_inherit_walks_up_from_gateway_owner()
    {
        var s = new Sample();
        s.Servers.Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "gw-servers" };   // credentials Inherit
        var g = ConnectionResolver.Resolve(s.Doc, s.App01.Id).Gateway;
        Assert.Equal("gw-servers", g.Host);
        Assert.Same(s.GwAcme, g.Credentials!.Credential);   // from Acme's gateway credentials
    }

    [Fact]
    public void Gateway_ignored_for_ssh_and_vnc()
    {
        var s = new Sample();
        Assert.False(ConnectionResolver.Resolve(s.Doc, s.Lnx01.Id).Gateway.Enabled);
        s.Lab01.Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "gw" };
        Assert.False(ConnectionResolver.Resolve(s.Doc, s.Lab01.Id).Gateway.Enabled);
    }

    [Theory]
    [InlineData(Protocol.Rdp, 3389)]
    [InlineData(Protocol.Ssh, 22)]
    [InlineData(Protocol.Vnc, 5900)]
    public void Default_ports(Protocol protocol, int port)
    {
        var doc = new ConnectionDocument();
        var host = new HostEntry { Name = "h", Address = "h", Protocol = protocol };
        doc.Root.Hosts.Add(host);
        Assert.Equal(port, ConnectionResolver.Resolve(doc, host.Id).Port);
    }

    [Fact]
    public void PathTo_returns_root_to_parent()
    {
        var s = new Sample();
        Assert.Equal([s.Doc.Root, s.Acme, s.Servers], ConnectionResolver.PathTo(s.Doc, s.App01.Id));
        Assert.Equal([s.Doc.Root, s.Acme], ConnectionResolver.PathTo(s.Doc, s.Servers.Id));
        Assert.Empty(ConnectionResolver.PathTo(s.Doc, s.Doc.Root.Id));
        Assert.Throws<KeyNotFoundException>(() => ConnectionResolver.PathTo(s.Doc, Guid.NewGuid()));
    }
}
