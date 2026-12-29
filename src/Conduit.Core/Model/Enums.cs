namespace Conduit.Core.Model;

public enum Protocol { Rdp, Ssh, Vnc }

/// <summary>What a credential is for. Only decides which fields the editor shows.</summary>
public enum CredentialKind { Windows, Ssh }

/// <summary>How a node gets its credentials. <see cref="Custom"/> = stored inline on the node.</summary>
public enum CredentialMode { Inherit, Vault, Ask, Custom }

public enum GatewayMode { Inherit, Off, On }
