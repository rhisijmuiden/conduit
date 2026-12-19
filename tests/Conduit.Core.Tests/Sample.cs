using Conduit.Core.Model;

namespace Conduit.Core.Tests;

/// <summary>
/// / (root, inherit)
///   Acme (vault "ADM Acme", gateway on: gw.acme.local with vault "GW Acme")
///     dc01 (RDP, inherit)
///     web01 (RDP, custom inline credential)
///     lnx01 (SSH, inherit)
///     Servers (inherit)
///       app01 (RDP, port 3390)
///   Lab (inherit, gateway off)
///     lab01 (VNC)
/// </summary>
internal sealed class Sample
{
    public ConnectionDocument Doc { get; } = new();
    public Credential AdmAcme { get; } = new() { Name = "ADM Acme", Username = "adm-piet", Domain = "ACME", Password = "s3cret!" };
    public Credential GwAcme { get; } = new() { Name = "GW Acme", Username = "gw-piet", Password = "gw-pass" };
    public Credential SshKey { get; } = new() { Name = "SSH key", Username = "root", PrivateKeyPem = "-----BEGIN KEY-----", Passphrase = "pp" };
    public Folder Acme { get; }
    public Folder Servers { get; }
    public Folder Lab { get; }
    public HostEntry Dc01 { get; }
    public HostEntry Web01 { get; }
    public HostEntry Lnx01 { get; }
    public HostEntry App01 { get; }
    public HostEntry Lab01 { get; }

    public Sample()
    {
        Doc.Vault.AddRange([AdmAcme, GwAcme, SshKey]);
        Dc01 = new HostEntry { Name = "dc01", Address = "dc01.acme.local", Notes = "domain controller" };
        Web01 = new HostEntry
        {
            Name = "web01", Address = "web01.acme.local",
            Credentials = new CredentialRef
            {
                Mode = CredentialMode.Custom,
                Inline = new Credential { Name = "inline", Username = "local-admin", Password = "inline-pw" },
            },
        };
        Lnx01 = new HostEntry { Name = "lnx01", Address = "lnx01.acme.local", Protocol = Protocol.Ssh };
        App01 = new HostEntry { Name = "app01", Address = "10.0.0.5", Port = 3390 };
        Lab01 = new HostEntry { Name = "lab01", Address = "lab01", Protocol = Protocol.Vnc };

        Servers = new Folder { Name = "Servers", Hosts = [App01] };
        Acme = new Folder
        {
            Name = "Acme",
            Notes = "customer Acme",
            Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = AdmAcme.Id },
            Gateway = new GatewaySettings
            {
                Mode = GatewayMode.On, Host = "gw.acme.local",
                Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = GwAcme.Id },
            },
            Hosts = [Dc01, Web01, Lnx01],
            Folders = [Servers],
        };
        Lab = new Folder { Name = "Lab", Gateway = new GatewaySettings { Mode = GatewayMode.Off }, Hosts = [Lab01] };
        Doc.Root.Folders.AddRange([Acme, Lab]);
    }
}
