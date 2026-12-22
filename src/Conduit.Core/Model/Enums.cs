namespace Conduit.Core.Model;

public enum Protocol { Rdp, Ssh, Vnc }

/// <summary>How a node gets its credentials. <see cref="Custom"/> = stored inline on the node.</summary>
public enum CredentialMode { Inherit, Vault, Ask, Custom }

public enum GatewayMode { Inherit, Off, On }
