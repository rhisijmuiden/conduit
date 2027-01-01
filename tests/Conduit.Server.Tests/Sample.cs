using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Sharing;

namespace Conduit.Server.Tests;

/// <summary>
/// / (root)
///   Acme (account "ADM Acme", gateway gw.example.com with account "GW Acme", notes)
///     dc01 (RDP)
///     Servers
///       app01 (RDP), lnx01 (SSH)
///   Lab (account "ADM Lab")
///     lab01 (SSH)
/// </summary>
internal sealed class Sample
{
    public ConnectionDocument Doc { get; } = new();
    public Credential AdmAcme { get; } = new() { Name = "ADM Acme", Username = "adm-acme", Domain = "ACME", Password = "s3cret-adm" };
    public Credential GwAcme { get; } = new() { Name = "GW Acme", Username = "gw-acme", Password = "s3cret-gw" };
    public Credential AdmLab { get; } = new() { Name = "ADM Lab", Username = "root", PrivateKeyPem = "s3cret-key", Passphrase = "s3cret-pp" };
    public HostEntry Dc01 { get; } = new() { Name = "dc01", Address = "dc01.example.com", Notes = "dc notes" };
    public HostEntry App01 { get; } = new() { Name = "app01", Address = "app01.example.com" };
    public HostEntry Lnx01 { get; } = new() { Name = "lnx01", Address = "LNX01.example.com", Protocol = Protocol.Ssh };
    public HostEntry Lab01 { get; } = new() { Name = "lab01", Address = "lab01.example.com", Port = 2222, Protocol = Protocol.Ssh };
    public Folder Servers { get; }
    public Folder Acme { get; }
    public Folder Lab { get; }

    public Sample()
    {
        Doc.Vault.AddRange([AdmAcme, GwAcme, AdmLab]);
        Servers = new Folder { Name = "Servers", Hosts = [App01, Lnx01] };
        Acme = new Folder
        {
            Name = "Acme",
            Notes = "acme notes",
            Credentials = Vault(AdmAcme),
            Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "gw.example.com", Credentials = Vault(GwAcme) },
            Hosts = [Dc01],
            Folders = [Servers],
        };
        Lab = new Folder { Name = "Lab", Credentials = Vault(AdmLab), Hosts = [Lab01] };
        Doc.Root.Folders.AddRange([Acme, Lab]);
        Doc.TrustHostKey("lnx01.example.com", 22, "ssh-ed25519", "key-lnx01");
        Doc.TrustHostKey("lab01.example.com", 2222, "ssh-ed25519", "key-lab01");
    }

    public RemoteConnections Shared() =>
        RemoteConnections.FromDocument(MasterExport.CreateShareable(Doc, new ExportOptions { IncludeUsernames = true }));

    public static CredentialRef Vault(Credential c) => new() { Mode = CredentialMode.Vault, VaultId = c.Id };
}
