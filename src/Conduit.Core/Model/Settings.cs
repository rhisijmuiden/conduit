namespace Conduit.Core.Model;

public sealed class GatewaySettings
{
    public GatewayMode Mode { get; set; } = GatewayMode.Inherit;
    public string? Host { get; set; }
    public int Port { get; set; } = 443;

    /// <summary>Gateway credentials, separate from the connection's.</summary>
    public CredentialRef Credentials { get; set; } = new();

    public bool UseConnectionCredentials { get; set; }
    public bool BypassForLocal { get; set; } = true;
}

public sealed class RdpOptions
{
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool FullScreen { get; set; }
    public bool RedirectClipboard { get; set; } = true;
    public bool RedirectDrives { get; set; }
    public bool RedirectPrinters { get; set; }
    public bool AdminSession { get; set; }
}

public sealed class SshOptions
{
    public string? TerminalFont { get; set; }
    public int FontSize { get; set; } = 13;
    public bool AgentForwarding { get; set; }
}

/// <summary>Per-document UI state (optional).</summary>
public sealed class DocumentSettings
{
    public List<Guid> OpenHostIds { get; set; } = [];
    public Guid? SelectedNodeId { get; set; }
}
