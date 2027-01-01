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
  CredentialKind? Kind;   // Windows | Ssh, which fields the editor shows; null = derived (EffectiveKind)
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

## Additions by JuniorPiet
Public additions on top of the contract above (contract API exists as written).

- **Solution**: `dotnet new sln` produced `Conduit.slnx` (not `.sln`).
- **Tests**: `tests/Conduit.Core.Tests` runs on VSTest (`UseMicrosoftTestingPlatformRunner=false`, `IsTestingPlatformApplication=false`) so plain `dotnet test` works on the .NET 10 SDK without a `global.json`.
- **Model defaults**: all `Id`s default to `Guid.NewGuid()`, collections and sub-objects are never null, `Protocol` defaults to `Rdp`. JSON is camelCase, enums as strings, nulls omitted.
- `Credential.HasSecret` (`[JsonIgnore]`): `Password` or `PrivateKeyPem` is set.
- `DocumentSettings { List<Guid> OpenHostIds; Guid? SelectedNodeId; }`.
- `ConnectionDocument.MasterNodeIds` (`List<Guid>`): ids of folders/hosts known from the master at the last export/update. Used by `UpdateFromMaster` to tell "deleted in master" from "added locally".
- `Conduit.Core.Model.DocumentQueries` (extension methods): `EnumerateFolders()` (excl. root), `EnumerateHosts()` (host + parent), `FindHost(id)`, `FindFolder(id)` (incl. root), `FindVaultCredential(id)`.
- `DocumentQueries.CountCredentialUsage()` -> `Dictionary<Guid,int>`: nodes (folders incl. root, hosts) that use each vault slot through connection or gateway credentials, a node counts once (DevPiet; used by the vault page).
- `ConnectionResolver.DefaultPort(Protocol)` and constants `DefaultRdpPort/DefaultSshPort/DefaultVncPort`. `Resolve`/`PathTo` throw `KeyNotFoundException` for unknown ids.

### Behaviour decisions
- **MustPrompt** is true for `Ask`, root `Inherit`, a missing vault slot / inline credential, and a credential without password and key. In the last case `Credential` is still set (username prefill, slot name).
- **SourceFolderId** = folder the setting came from; `null` = set on the host itself. `SourceDescription` is English debug text; the UI should build its own (localised) text from `SourceFolderId` and the credential.
- **Gateway**: root `Inherit` = Off. Disabled gateway = `Enabled=false, Port=443, Credentials=null`. Gateway credentials with mode `Inherit` walk up from the node that switched the gateway on, through the ancestors' `Gateway.Credentials` (whatever their gateway mode); root `Inherit` = MustPrompt.
- **Errors**: `WrongPasswordException` = GCM tag mismatch, i.e. wrong password **or** modified ciphertext/tag/header (AES-GCM cannot tell them apart). `CorruptFileException` = bad magic, truncated file, bad header length, unreadable header JSON, unsupported `v`/`kdf`, wrong salt/nonce length, KDF params out of range (m <= 1 GiB, t <= 10, p <= 16, m x t <= 2 GiB; tightened by SecPiet), a file over 256 MiB, or decrypted JSON that is not a document. Empty master password => `ArgumentException`.
- **Save**: new salt + nonce every save; writes `<path>.tmp`, then `File.Replace(tmp, path, path.bak)` (or `File.Move` for a new file). Load always uses the header's KDF params.
- **Export**: new `DocumentId`; `MasterDocumentId = source.MasterDocumentId ?? source.DocumentId`; `Settings` reset. Domain is dropped together with Username unless `IncludeUsernames`. Inline credentials on hosts **and folders** (connection and gateway) become vault slots named `"<node> credential"` / `"<node> gateway credential"`, with a **deterministic id** derived from the node id, so a re-export keeps the same slot and the colleague's secret survives `UpdateFromMaster`. `IncludeGateways=false` resets every gateway to `Inherit` (= Off). With `FolderIds`, the selected folders keep their subtree, ancestors are kept as empty containers (their credential/gateway settings stay, so inheritance works), root hosts are dropped unless the root id is selected, and unused vault slots are dropped.
- **UpdateFromMaster**: throws `InvalidOperationException` if `local.MasterDocumentId` points to another master. The folder tree is taken from the master; local changes to master nodes are overwritten. Local-only nodes are kept under their old parent (root if that parent is gone). Counts are folders + hosts. Vault: matched slots keep local secrets/username, name follows master; new master slots are added empty (username kept if the master has one); local-only slots stay.

### Known SSH hosts (session hosts round)
- `ConnectionDocument.KnownHosts` (`List<KnownHost>`): `KnownHost { string Host; int Port; string KeyType; string Fingerprint; DateTimeOffset? AddedUtc; }`. Host is stored trimmed + lower case; Fingerprint is the unpadded base64 SHA-256 (OpenSSH style, a leading `SHA256:` is stripped).
- `Conduit.Core.Model.KnownHostQueries`: `CheckHostKey(host, port, keyType, fingerprint)` -> `HostKeyStatus { Unknown, Trusted, Mismatch }`, `TrustHostKey(...)` (replaces every key stored for host+port).
- A key of another type than the stored one is a `Mismatch`, see "Security notes by SecPiet".
- Host keys are not secret: they are encrypted with the file like everything else and **are kept in master exports** (`CreateShareable` copies them), so colleagues start with the same trusted keys. `UpdateFromMaster` leaves the local list alone.

### App: session hosts and updates (JuniorPiet)
- `Views/Sessions/SessionViewBase`: shared `ISessionView` plumbing (state on the UI thread, status overlay with reconnect, content slot). `ConnectAsync` never throws: errors end in `Failed` with a localized `LastError`. Overlay and HwndHost content are never visible together (airspace).
- `SessionFactory(IHostKeyStore)` replaces `PlaceholderSessionFactory` (removed with `PlaceholderSessionView` and the `Session_PreviewNote` key).
- **RDP** `RdpSessionView`: `RoyalApps.Community.Rdp.WinForms` 2.1.1 `RdpControl` (embedded mode) in a `WindowsFormsHost`. Maps address/port, username/domain/password, NLA on, `RdpOptions` (fixed size -> SmartSizing, else SmartReconnect to follow the tab; full screen; clipboard/drive/printer redirection; `ConnectToAdministerServer`), auto-reconnect, RD Gateway (`BypassLocalAddresses` or `Always`, explicit profile, `host:port` when port != 443, separate gateway credentials, `GatewayCredSharing` when the resolver returned the connection credential for the gateway).
- **SSH** `SshSessionView`: SSH.NET 2026.0.1, `xterm-256color` shell stream, auth = private key (+ passphrase) and/or password + keyboard-interactive (hidden prompts answered with the password). Terminal = `TerminalWebView`: WebView2 1.0.4402.50 + xterm.js 6.0.0 + addon-fit 0.11.0 (from the npm registry tarballs, sha512 checked, files verbatim under `src/Conduit.App/Assets/terminal/` with their MIT licences) served from embedded resources at `https://conduit.terminal/`. WebView2 user data: `%LocalAppData%\Conduit\WebView2`. Status lines are written into the terminal; Enter reconnects after an end/failure. Clipboard (text, through the host): copy = Ctrl+C with a selection, Ctrl+Shift+C, Ctrl+Insert, right click on a selection; paste = Ctrl+V, Ctrl+Shift+V, Shift+Insert, right click without a selection. Control characters are left out of a paste. Ctrl+C without a selection is the interrupt; a literal Ctrl+V cannot be typed. After a change to `terminal.js` run `tests/terminal-page/terminal-page-test.cjs`.
- **Host keys**: `Services/IHostKeyStore` / `DocumentHostKeyStore` (uses `MainViewModel.CurrentDocument`, trusting marks the file dirty). Unknown key -> `HostKeyPromptWindow` (Cancel / Connect once / Trust and connect); changed key, also when only the key type is new -> warning variant, Cancel focused, "Replace key and connect" as danger button.
- **VNC** `VncSessionView`: noVNC 1.7.0 (`Assets/vnc/novnc`, unmodified, MPL-2.0) in WebView2 (`VncWebView`), without network access. `VncConnection` (Conduit.Core) owns the socket and does the RFB version + security handshake: None, VNC password, and VeNCrypt with certificate (X509*) or anonymous TLS (TLS*). noVNC only does RA2ne, Tight, Apple and MS-Logon II sign-in. Server certificates and keys go through `IHostKeyStore` with key types `vnc-x509` / `vnc-rsa`. `VncPump` = acknowledged flow control. A classic VNC password request is never answered with an account (a credential with a username). The local clipboard only goes out on a paste shortcut. A hidden screen (other tab, lock screen) is view only.
- To update noVNC: replace `core/`, `vendor/` and the licence files from the npm package, then run `tests/vnc-page/vnc-page-test.cjs`.
- **Updates** `Services/VelopackUpdateService` (Velopack 1.2.161): `GithubSource("https://github.com/rhisijmuiden/conduit", accessToken: null, prerelease: Test)`, `ExplicitChannel` `prod` / `test`, `AllowVersionDowngrade` on Production (switching back from Test). Not installed via Velopack -> `IsInstalled=false` (App interface `IUpdateInstallState`), `CheckAsync` returns null and the Info dialog shows `Info_StatusNotInstalled`. The repository is public, so update checks are anonymous (no token).
- **Entry point**: `Program.Main` (`StartupObject`) runs `VelopackApp.Build().Run()` before WPF; `App.xaml` is a `Page` now, not the `ApplicationDefinition`.

### Polish round (JuniorPiet)
- **`tests/Conduit.App.Tests`** (`net10.0-windows`, WPF, xunit.v3, VSTest like the Core tests) **runs on Windows only**: its csproj sets `IsTestProject=false` when `$(OS) != Windows_NT`, so on Linux it only builds and `dotnet test Conduit.slnx` runs the Core suite. It creates the `App` once on an STA thread (`WpfApp.Run`, `Application.ResourceAssembly = Conduit`), loads `App.xaml` + `Themes/*.xaml`, builds `MainWindow`, the pages and every dialog in Dark/EN and Light/NL without showing them (template + measure), checks Dark/Light have the same keys, and holds regression tests for the items below. New window or dialog = add it to `XamlLoadTests`.
- **Plurals**: `Loc.Plural(key, n)` formats `{key}_One` (n == 1) or `{key}_Other` with n as `{0}`. Count nouns are `Count_*` keys (`Count_Folder`, `Count_Host`, `Count_EmptyCredential`, `Count_NewCredential`, `Count_OpenSession`, `Count_FolderOrHost`); sentences take the formatted count as a placeholder (`Status_DocumentSummary` = `"{0}, {1}"`). No more `host(s)` / `map(pen)`. `check-strings.py` treats a literal passed to `Loc.Plural` as using both keys.
- **Segmented controls**: RadioButtons bind `IsChecked` two-way (no `Command`), so keyboard, arrow keys and UI Automation `Select` act like a click. `MainViewModel.Language` has a setter; the side nav binds `CurrentPage` two-way (Vault falls back to Sessions while locked).
- **Properties dialog**: after a failed OK, every edit re-validates (the message clears once fixed). The inheritance preview uses the unsaved name of the edited host/folder and says `Props_InheritNotSet` when a host inherits and no folder sets anything (instead of "set on the host").
- **README pictures**: `ScreenshotTests` draws the real windows with made-up data when `CONDUIT_SCREENSHOTS` is set; the release workflow calls `screenshots.yml`, which puts the result on the branch `screenshots` (one commit, replaced every production release). Needs a screen larger than 1280 x 800 at 100%.
- `AppSettingsService(string path)` for tests; the default constructor still uses `%AppData%\Conduit\settings.json`.

## App notes by DesignPiet
Seams in `src/Conduit.App` that the next Piet plugs into. Shell code only talks to these.

**Sessions** (`Views/Sessions/ISessionView.cs`)
```csharp
public enum SessionState { Idle, Connecting, Connected, Disconnected, Failed }
public sealed record SessionConnectRequest(ResolvedConnection Connection, Credential? Credential, Credential? GatewayCredential);
public interface ISessionView : IDisposable {
  string Title { get; } Protocol Protocol { get; } SessionState State { get; } string? LastError { get; }
  FrameworkElement View { get; }                       // placed in the tab content area
  event EventHandler? StateChanged;                    // raise on the UI thread
  Task ConnectAsync(SessionConnectRequest request, CancellationToken ct = default);
  void Disconnect();
}
public interface ISessionFactory { ISessionView Create(SessionConnectRequest request); }
```
- The shell resolves credentials before `Create`: `MustPrompt` is answered by a prompt dialog (optionally saved into the empty vault slot), gateway credentials are prompted separately unless `UseConnectionCredentials`. Hosts never prompt and never persist credentials.
- Every open session's `View` stays in the visual tree; inactive tabs are only `Collapsed`, so ActiveX / `WindowsFormsHost` hosts are not re-created on tab switch. `Dispose` is called once after the tab closes.
- `PlaceholderSessionFactory` returned a preview view per protocol; replaced by `SessionFactory` (see Additions by JuniorPiet).

**Updates**: `App.xaml.cs` creates `VelopackUpdateService` (was `FakeUpdateService`); the Info dialog and Settings page already drive `Channel`, `CheckAsync` and `DownloadAndRestartAsync`. The channel is stored in `%AppData%\Conduit\settings.json` (preferences only, no secrets).

**File lifecycle**: `Services/DocumentSession` owns the open `ConnectionDocument`, its path and the master password as a `char[]` (wiped on lock/close). Passwords come from `PasswordBox.SecurePassword` via `SecretText.ToChars`. Change master password re-saves the whole document with the new password (so unsaved edits are included) instead of `ConnectionFile.ChangePasswordAsync`. Master and export passwords need at least 10 characters (`UnlockViewModel.MinPasswordLength`).

**Theme and text**: brushes are `{Name}Brush` / colours `{Name}Color` for every token in `brand/tokens.json`, plus derived `Hover`, `Pressed`, `{Rdp,Ssh,Vnc,Warning,Accent,Danger}Tint` (opaque), `Focus`, `Success`, `InputBg`, `Scrim`, `TitleBar`, `Danger`. Regenerate with `python3 src/Conduit.App/Themes/generate-themes.py` (prints WCAG checks). `Danger` is not in `tokens.json` yet (proposal: add it there). Fonts: `UiFont`, `MonoFont`. UI text: `{l:Loc Key}` in XAML, `Loc.Get/Format` in code; check with `python3 src/Conduit.App/Resources/check-strings.py`.

## Performance notes by DevPiet
Measured on the dev box (4 cores, .NET 10, Release) with a generated document of 5,000 hosts / 500 folders / 200 vault credentials.

- **Lookups stay linear, no index**: the model is edited in place by the App, so an index would need invalidation on every edit. `FindHost` ~5 us, `Resolve` ~7 us, no allocations.
- **Cloning** (`Serialization/Cloner`) is hand-written; **node comparison** in `UpdateFromMaster` uses `Serialization/ModelComparer`. Both must list every model property: `ClonerTests` / `ModelComparerTests` fill every public property through reflection and fail when one is missed. Adding a property to the model = add it to both.
- **Plaintext buffers**: `ConnectionFile` serializes into `Storage/SensitiveBufferWriter` (pinned, wiped on growth and dispose, never from `ArrayPool`) and decrypts into a pinned array that is wiped. Production KDF unchanged (m=64 MiB, t=3, p=2: ~125 ms here); `SaveAsync`/`LoadAsync` run it on the thread pool.
- **SSH output**: `Conduit.Core.Sessions.OutputCoalescer` batches reads for the UI thread: an idle terminal gets the first chunk at once, under load deliveries are >= 8 ms apart, a 256 KiB batch is sent at once and the reader waits while it is pending (backpressure). `FlushSoon()` before posting the "ended" line keeps the order. `TerminalWebView.WriteBytes` builds the `out` message in one string without the reflection serializer.
- **SSH keyboard-interactive**: hidden prompts that look like a password prompt (password / wachtwoord / passwort / ...) get the stored password; every other prompt (OTP, MFA, second factor after a key) is asked with `PasswordPromptWindow` ("The server asks: ..."). Keyboard-interactive is now offered also when no password is stored. Agent forwarding: not supported by SSH.NET, `SshOptions.AgentForwarding` is ignored.
- **Updates**: `AllowVersionDowngrade` only when the channel is Production and the installed package was built for another channel (`VelopackLocator.Current.Channel`), i.e. right after switching back from Test.
- **Tree**: every TreeView level uses a `VirtualizingStackPanel` (recycling, pixel scrolling). Connected dots are recomputed with one pass over the sessions and one over the tree.

## Security notes by SecPiet
- **KDF caps** (`ConnectionFile`): header params must satisfy m <= 1 GiB, t <= 10, p <= 16 and m x t <= 2 GiB (the default 64 MiB x 3 is ~10x below), files over 256 MiB (`MaxFileLength`) are refused unread. A shared file is untrusted input and the KDF runs before the password is checked.
- **Backup after a password change**: `ConnectionFile.BackupPath(path)` / `DeleteBackup(path)` (public). `ChangePasswordAsync` and `DocumentSession.ChangePasswordAsync` delete the `.bak`, which would otherwise still open with the old password.
- **RDP server authentication**: `RdpSessionView` sets `AuthenticationLevel = PromptIfAuthenticationFails` (mstsc behaviour). The RoyalApps default is `NoAuthenticationOfServer`.
- **Update from master** always shows `UpdateOverviewWindow` first, built from `MasterExport.PreviewUpdate` (works on a copy). Hosts are compared by their resolved connection, so a changed folder shows on every host it affects. A host needs a review when a stored credential would go to a new or changed destination, when the destination, account or gateway of a host the user already has changes (they may type the password), or when local drives become available to it. A new name for a filled credential needs one too; applying then needs an explicit check mark. Master files with duplicate ids, ids reused for another kind of node, undefined enum values or more than 50,000 nodes are refused. A local-only folder that is kept loses the nodes the master places elsewhere.
- **Known hosts**: any other key stored for host:port is a `Mismatch`, whatever its type. The same fingerprint under another algorithm name is `Trusted`. `TrustHostKey` replaces all keys of host:port. A partial export only carries the keys of the exported SSH hosts.
- **Auto-lock** (`AutoLockService` -> `MainViewModel.AutoLockAsync`): on Windows lock, user switch, dropped remote session or sleep, and after `LockAfterIdleMinutes` (default 15, 0 = never) without input in the whole Windows session. It cancels open dialogs, saves, and wipes the document and master password. Connected sessions stay connected behind the lock screen; they only come back with the same file (path and `DocumentId`), any other file closes them. Their own credentials stay in memory as long as the tab exists. Code that shows a dialog or awaits must check afterwards that the document is still open. While locked no host key can be verified, so a new key is refused; the key accepted for a running session stays accepted when the server rekeys.
- **Saving** (`ConnectionFile.SaveAsync`) works on its own copy of the document and password, so locking or editing during a save is safe. The shell runs saves one at a time.
- **Text from files and servers** goes through `DisplayText.Clean` before it is shown in a security decision.
- **New passwords** (create, change, export) are refused by `PasswordPolicy.IsTooCommon` when they are a well-known word with digits or symbols around it.

## Connection server (step 1: sign in and read)
Design: `docs/superpowers/specs/2026-12-29-connection-server-design.md`. Administrator guide: `docs/SERVER.md`.

- **`Conduit.Core/Remote`** is the wire format of both sides. `RemoteAccount` has no field for a secret, and `EnsureNoSecrets` refuses a tree with a credential on a node, when sending and when reading.
- **A linked file** is an ordinary `.cdx` with `ConnectionDocument.Server` (`ServerLink`). The server's tree is its master: `ServerSync.Preview` / `Apply` wrap `MasterExport`. Own accounts stay in the vault by slot id. Exports drop the link.
- **`Conduit.Server`**: `AccessFilter` is the only place that decides what a user sees. A hidden folder above a visible one is sent as id and name, plus the settings a visible host inherits from it; tests compare the resolver's outcome with the full tree. Everything needs a signed-in user unless an endpoint says otherwise.
- **Settings page of the server** (`Conduit.Server/Admin`, static files in `Admin/Page`): opened with a one-time code from the command `setup-code`, so it does not depend on Microsoft sign-in. Every call needs the header `X-Conduit-Admin`. Settings are tried on Microsoft first, then saved; `RestartSignal` rebuilds the web server in the same process. No inline script or style (CSP), texts in EN and NL in `app.js`.
- **`Conduit.App/Remote`**: `ServerReader` keeps the order identity check, sign-in, token. `IServerSignIn.SignInAsync` shows a window, so call it only after a click. Failures are always a `ServerException`.
- **Refresh** changes the open document: go through `WhenFreeAsync` first and check `IsCurrent` after every await or dialog.
- **The server is not trusted blindly.** `ServerSync.Preview` refuses a list that could not be saved and opened again (depth, size), so always call it before `Apply`. SSH keys from the server are stored with `KnownHost.FromServer` and give `HostKeyStatus.Vouched`: the user is still asked at the first connection. A filled credential is never changed by an update, except its name. The sign-in scope is always `ServerInfo.ScopeFor(ClientId)`.
- **Show an address with `HostAddress.Display`**, never with your own `host:port` text: hidden characters become visible and a name with foreign letters gets its `xn--` form. `EnsureValid` refuses a master or server list with whitespace or hidden characters inside an address, or an IPv4 address that is not four plain numbers (`10.1.2.010` is 10.1.2.8).
- **First use of a filled account** (linked files only): `ConnectAsync` stops at `AccountDestinations.Unchecked` and shows `AccountCheckWindow` with every host and gateway that gets the account. Accepted accounts are in `ServerLink.CheckedAccounts`; `ServerSync.Apply` drops the ones that were emptied, because hosts are added without a review while an account is empty.
- **No token without a click for a new address**: `ApprovedServers` (app settings, not the file) lists the addresses signed in to on this PC. For any other, a silent refresh stops at "sign in needed" before it contacts the address.
- **Limits measured with 5,000 hosts**: filtering about 40 ms per request on the server, preview and apply about 200 ms in the app.

## Groups
- `ConnectionDocument.Groups` (`List<ConnectionGroup> { Id, Name, HostIds }`): connections that belong together, next to the folder tree. A host keeps its folder and can be in several groups. Files without the property open with no groups; an id without a host is ignored (`GroupQueries.HostsOf`), deleting a host takes it out (`RemoveFromGroups`). A Conduit from before groups drops them when it saves the file.
- **Export** carries groups with the exported hosts only; a partial export leaves out groups without any. **Update from master**: `MasterGroupIds` works like `MasterNodeIds`. The master decides on its groups and its hosts in them; the user's own groups, and their own hosts in a master group, stay. In a file linked to a server a group of the user keeps the id of a host that is gone: it comes back with the access to it. `UpdatePreview.Groups` lists the changes. Groups never influence how a host connects.
- **App** (`MainViewModel.Groups.cs`, `Views/GroupBar`): opening a group only shows its bar between the tabs and the session, it connects nothing. A click on a connection switches to its open session or connects. A session is in at most one group (`SessionTabViewModel.GroupId`).
- `Sessions` keeps the order of opening and feeds the session area; `Tabs` has the same items in tab strip order. **Never move items in `Sessions`**: that takes the native session window out of the visual tree.
