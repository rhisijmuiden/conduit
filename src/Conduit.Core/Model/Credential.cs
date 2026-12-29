using System.Text.Json.Serialization;

namespace Conduit.Core.Model;

/// <summary>A credential in the vault. The Name is a slot name that survives a master export.</summary>
public sealed class Credential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>Null in files from before this setting: see <see cref="EffectiveKind"/>.</summary>
    public CredentialKind? Kind { get; set; }

    public string? Username { get; set; }
    public string? Domain { get; set; }

    // Secrets: never exported.
    public string? Password { get; set; }
    public string? PrivateKeyPem { get; set; }
    public string? Passphrase { get; set; }

    /// <summary><see cref="Kind"/>, or SSH when unset and there is a private key without a domain.</summary>
    [JsonIgnore]
    public CredentialKind EffectiveKind =>
        Kind ?? (PrivateKeyPem is not null && Domain is null ? CredentialKind.Ssh : CredentialKind.Windows);

    [JsonIgnore]
    public bool IsEmptySlot => Username is null && Password is null && PrivateKeyPem is null;

    /// <summary>True when there is something to authenticate with (password or private key).</summary>
    [JsonIgnore]
    public bool HasSecret => Password is not null || PrivateKeyPem is not null;
}

public sealed class CredentialRef
{
    public CredentialMode Mode { get; set; } = CredentialMode.Inherit;
    public Guid? VaultId { get; set; }
    public Credential? Inline { get; set; }
}
