# Conduit v1 contract (Core <-> App)

Solution `Conduit.sln`, .NET 10. `Directory.Build.props` sets `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`, `TreatWarningsAsErrors=true`, `EnableWindowsTargeting=true`.

| Project | Target | Owner |
|---|---|---|
| `src/Conduit.Core` | `net10.0` (no Windows deps) | JuniorPiet |
| `tests/Conduit.Core.Tests` | `net10.0`, xunit.v3 | JuniorPiet |
| `src/Conduit.App` | `net10.0-windows`, WPF + `UseWindowsForms` | DesignPiet (shell/UI), JuniorPiet (sessions, updates) |

## Namespace `Conduit.Core.Model`
All model classes are mutable POCOs, serialised with System.Text.Json source generation.

```csharp
public enum Protocol { Rdp, Ssh, Vnc }
public enum CredentialMode { Inherit, Vault, Ask, Custom }   // Custom = inline on host
public enum GatewayMode { Inherit, Off, On }

public sealed class Credential {            // lives in Vault
  Guid Id; string Name;                     // "ADM Acme" (a slot name, survives export)
  string? Username; string? Domain;
  string? Password; string? PrivateKeyPem; string? Passphrase;  // secrets, never exported
  bool IsEmptySlot => Username is null && Password is null && PrivateKeyPem is null;
}

public sealed class CredentialRef { CredentialMode Mode; Guid? VaultId; Credential? Inline; }

public sealed class GatewaySettings {
  GatewayMode Mode; string? Host; int Port = 443;
  CredentialRef Credentials;                // gateway credentials, separate from the connection's
  bool UseConnectionCredentials; bool BypassForLocal = true;
}

public sealed class RdpOptions { int? Width; int? Height; bool FullScreen; bool RedirectClipboard = true; bool RedirectDrives; bool RedirectPrinters; bool AdminSession; }
public sealed class SshOptions { string? TerminalFont; int FontSize = 13; bool AgentForwarding; }

public sealed class Folder {
  Guid Id; string Name; List<Folder> Folders; List<HostEntry> Hosts;
  CredentialRef Credentials;   // default Mode = Inherit
  GatewaySettings Gateway;     // default Mode = Inherit
  string? Notes;
}

public sealed class HostEntry {
  Guid Id; string Name; string Address; int? Port; Protocol Protocol;
  CredentialRef Credentials; GatewaySettings Gateway;   // default Inherit
  RdpOptions Rdp; SshOptions Ssh; string? Notes;
}

public sealed class ConnectionDocument {
  int SchemaVersion = 1; Guid DocumentId;
  Guid? MasterDocumentId;                   // set when created from a shared master export
  Folder Root;                              // root folder "/" (name not shown)
  List<Credential> Vault;
  DocumentSettings Settings;                // e.g. last-opened tabs (optional)
}
```

## Namespace `Conduit.Core.Resolution`
```csharp
public sealed record ResolvedCredential(Credential? Credential, bool MustPrompt, string SourceDescription, Guid? SourceFolderId);
public sealed record ResolvedGateway(bool Enabled, string? Host, int Port, ResolvedCredential? Credentials, bool BypassForLocal, Guid? SourceFolderId);
public sealed record ResolvedConnection(HostEntry Host, string Address, int Port, ResolvedCredential Credentials, ResolvedGateway Gateway);

public static class ConnectionResolver {
  // Walks from host up to root. Inherit = ask parent; root Inherit = MustPrompt.
  // Default ports: RDP 3389, SSH 22, VNC 5900. Gateway only applies to Rdp.
  // UseConnectionCredentials => gateway uses the connection's resolved credentials.
  public static ResolvedConnection Resolve(ConnectionDocument doc, Guid hostId);
  public static IReadOnlyList<Folder> PathTo(ConnectionDocument doc, Guid nodeId); // root..parent
}
```

## Namespace `Conduit.Core.Storage` — file format `.cdx`
```
magic "CDX1" (4 bytes) | header length (uint32 LE) | header JSON (UTF-8) | ciphertext | tag (16 bytes)
header: { "v":1, "kdf":"argon2id", "m":65536, "t":3, "p":2, "salt":b64(16), "nonce":b64(12) }
cipher: AES-256-GCM, key = Argon2id(masterPassword, salt), AAD = magic + header bytes
plaintext: UTF-8 JSON of ConnectionDocument
```
```csharp
public sealed class WrongPasswordException : Exception;
public sealed class CorruptFileException : Exception;
public static class ConnectionFile {
  public static Task SaveAsync(string path, ConnectionDocument doc, ReadOnlyMemory<char> masterPassword, CancellationToken ct = default); // atomic: write temp + File.Replace/Move, keep .bak
  public static Task<ConnectionDocument> LoadAsync(string path, ReadOnlyMemory<char> masterPassword, CancellationToken ct = default);
  public static Task ChangePasswordAsync(string path, ReadOnlyMemory<char> oldPw, ReadOnlyMemory<char> newPw, CancellationToken ct = default);
}
```
Zero key material after use (`CryptographicOperations.ZeroMemory`). KDF parameters are read from the header so they can be raised later.

## Namespace `Conduit.Core.Sharing`
```csharp
public sealed class ExportOptions { bool IncludeGateways = true; bool IncludeUsernames; bool IncludeNotes = true; ISet<Guid>? FolderIds; /* null = all */ }
public static class MasterExport {
  // Deep copy; every Vault credential becomes an empty slot (same Id + Name, Username kept only if IncludeUsernames, secrets null).
  // Inline (Custom) host credentials become new empty vault slots named "<host> credential". Sets MasterDocumentId = source DocumentId.
  public static ConnectionDocument CreateShareable(ConnectionDocument source, ExportOptions options);
  // Brings folders/hosts from master into local: add new, update changed (match by Id), remove those deleted in master.
  // Local vault secrets are kept (match slot by Id); new slots are added empty. Returns a summary.
  public static MergeResult UpdateFromMaster(ConnectionDocument local, ConnectionDocument master);
}
public sealed record MergeResult(int Added, int Updated, int Removed, int NewEmptySlots);
```
Export may be saved with its own password via `ConnectionFile.SaveAsync`.

## Namespace `Conduit.Core.Updates`
```csharp
public enum UpdateChannel { Production, Test }   // maps to Velopack channels "prod" and "test", git branches main / test
public interface IUpdateService { string CurrentVersion { get; } UpdateChannel Channel { get; set; } Task<UpdateInfo?> CheckAsync(CancellationToken ct); Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct); }
public sealed record UpdateInfo(string Version, string? ReleaseNotesMarkdown);
```

## App rules
- UI text only through `Resources/Strings.resx` (EN) and `Strings.nl.resx` (NL). Language switch at runtime without restart.
- Themes from `brand/tokens.json` -> `Themes/Dark.xaml`, `Themes/Light.xaml`; switch at runtime.
- Layout per the sketch: https://claude.ai/artifact/11Gxbd6wVACinCcnfKh7Jx
- MVVM with CommunityToolkit.Mvvm. Session hosts implement `ISessionView` (Connect/Disconnect, Title, Protocol, State) so tabs can mix RDP, SSH and VNC.
- Packages: WPF-UI, CommunityToolkit.Mvvm, RoyalApps.Community.Rdp.WinForms (RDP + RD Gateway), SSH.NET, Velopack, Konscious.Security.Cryptography.Argon2 (Core).
