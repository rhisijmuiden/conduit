namespace Conduit.Core.Model;

public sealed class Folder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<Folder> Folders { get; set; } = [];
    public List<HostEntry> Hosts { get; set; } = [];
    public CredentialRef Credentials { get; set; } = new();
    public GatewaySettings Gateway { get; set; } = new();
    public string? Notes { get; set; }
}

public sealed class HostEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int? Port { get; set; }
    public Protocol Protocol { get; set; } = Protocol.Rdp;
    public CredentialRef Credentials { get; set; } = new();
    public GatewaySettings Gateway { get; set; } = new();
    public RdpOptions Rdp { get; set; } = new();
    public SshOptions Ssh { get; set; } = new();
    public VncOptions Vnc { get; set; } = new();
    public string? Notes { get; set; }
}

public sealed class ConnectionDocument
{
    public int SchemaVersion { get; set; } = 1;
    public Guid DocumentId { get; set; } = Guid.NewGuid();

    /// <summary>Set when this document was created from a shared master export.</summary>
    public Guid? MasterDocumentId { get; set; }

    /// <summary>
    /// Addition: ids of folders/hosts that came from the master at the last import/update.
    /// Lets <c>MasterExport.UpdateFromMaster</c> tell "deleted in master" apart from "added locally".
    /// </summary>
    public List<Guid> MasterNodeIds { get; set; } = [];

    /// <summary>Set when the folders and hosts come from a connection server.</summary>
    public ServerLink? Server { get; set; }

    /// <summary>Root folder "/" (name not shown).</summary>
    public Folder Root { get; set; } = new();

    public List<Credential> Vault { get; set; } = [];

    /// <summary>Connections that belong together. Missing in files from before groups: then empty.</summary>
    public List<ConnectionGroup> Groups { get; set; } = [];

    /// <summary>Ids of groups that came from the master at the last import/update, like <see cref="MasterNodeIds"/>.</summary>
    public List<Guid> MasterGroupIds { get; set; } = [];

    public DocumentSettings Settings { get; set; } = new();

    /// <summary>Addition: trusted SSH host keys, see <see cref="KnownHostQueries"/>.</summary>
    public List<KnownHost> KnownHosts { get; set; } = [];
}
