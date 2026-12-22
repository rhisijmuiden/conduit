# Conduit security review (SecPiet)

Date: 2026-12-19. Branch `claude/windows-client`, reviewed after commit `1278a9f`.
Scope: `src/Conduit.Core`, `src/Conduit.App`, `tests`, the bundled terminal assets, NuGet dependencies and the git history.
Not in scope (agreed with Reinder): own SMTP, FTP/FTPS/SCP backup. There is no admin role: Conduit is a single-user desktop app, and every user is the admin of their own file (see "Admin concept" below).

## Verdict: **GREEN**

Two high findings were open at the start of the review: RDP did not authenticate the server, and the `.bak` file kept the old master password. Both are fixed in this commit, with tests. Five medium findings remain. None is critical or high. Three of them need a decision from Reinder (see the end of this file).

| Severity | Fixed | Open |
|---|---|---|
| Critical | 0 | 0 |
| High | 2 (H1, H2) | 0 |
| Medium | 3 (M1, M5, M6) | 3 (M2-M4) |
| Low | 1 (L8) | 7 (L1-L7) |

Verification after the fixes: `dotnet build Conduit.slnx --no-incremental` gives 0 warnings and 0 errors, and `dotnet test Conduit.slnx` passes 148 of 148 (135 before, plus 13 new). `check-strings.py` reports 334 keys and 0 errors. No UI text changed.

---

## Dependencies

`dotnet list Conduit.slnx package --vulnerable --include-transitive` found no vulnerable packages in App, Core or Tests.
`--outdated` found nothing in App or Core. In Tests only: Microsoft.NET.Test.Sdk 18.0.2 (latest 18.13.0) and xunit.runner.visualstudio 3.1.5 (latest 4.0.2). These are test-only and carry no risk.

I also searched online for advisories. The GitHub advisory API and OSV are blocked from this sandbox, so I used web sources (GitLab advisory DB, Snyk, Mend, vendor pages):

| Package | Version | Advisories found | Status |
|---|---|---|---|
| SSH.NET | 2026.0.1 | CVE-2026-48798 (ScpClient recursive download, arbitrary file write) and CVE-2026-85756 (ScpClient path handling, command injection). Both are fixed in 2026.0.0. | Not affected: the version is patched, and Conduit does not use `ScpClient`. |
| BouncyCastle.Cryptography (transitive, via SSH.NET) | 2.7.0 | CVE-2026-63575 (PKCS#12 KDF loop DoS), affects 2.0.0 up to but not including 2.7.0 | Not affected: 2.7.0 is the fixed version. |
| Velopack | 1.2.161 | none | OK. Feed integrity is discussed in M3. |
| Microsoft.Web.WebView2 | 1.0.4402.50 | none for the SDK. The runtime is the Evergreen runtime and is patched by Windows/Edge update. | OK |
| RoyalApps.Community.Rdp.WinForms | 2.1.1 | none (its default server authentication level is unsafe, see H1) | OK after H1 |
| Devolutions.MsRdpEx (transitive) | 2026.11.12 | none | OK |
| Konscious.Security.Cryptography.Argon2 | 1.3.1 | none (it does not wipe memory, see L1) | OK |
| WPF-UI 4.3.0, CommunityToolkit.Mvvm 8.4.2, Newtonsoft.Json 13.0.3 (transitive) | | none | OK |
| @xterm/xterm (bundled) | 6.0.0 | none (Snyk: "no direct vulnerabilities"). The only historic xterm.js advisory is CVE-2019-0542, for versions below 3.8.1. | OK |
| @xterm/addon-fit (bundled) | 0.11.0 | none | OK |

Git history: `git log -p --all` contains no real secrets. The only password literals are test fixtures (`"s3cret!"`, `"jan-pw"` and similar in `tests/`). No `.cdx`, `.pem`, `.pfx`, `.env` or `settings.json` file was ever committed.

---

## High

### H1. RDP connected to any server without authenticating it. FIXED
`src/Conduit.App/Views/Sessions/RdpSessionView.cs:110` (before the fix). The old TODO said "server authentication keeps the library default (mstsc asks when the certificate is not trusted)". That is wrong. I decompiled RoyalApps 2.1.1: `SecurityConfiguration.AuthenticationLevel` is a plain enum property with default value 0, `NoAuthenticationOfServer`, and the library always copies it to `IMsRdpClientAdvancedSettings.AuthenticationLevel`. So the control never checked the server identity and never warned.

**Abuse scenario:** an attacker on the same network (hotel or guest Wi-Fi, ARP or DNS spoofing, a rogue AP) intercepts a connection to `dc01:3389`. They answer the negotiation with "TLS only, no CredSSP" (the downgrade the Seth tool performs) and present a self-signed certificate. With level 0 the client continues without a warning and sends the stored ADM credentials in the Client Info PDU, which the attacker decrypts. Even when CredSSP is used, an unverified server can harvest NetNTLMv2 responses for offline cracking.

**Fix (applied):** `config.Security.AuthenticationLevel = AuthenticationLevel.PromptIfAuthenticationFails;` at `RdpSessionView.cs:113`. This is mstsc's own behaviour: the connection is silent when Kerberos or a trusted certificate proves the server, and the ActiveX control shows its "identity of the remote computer cannot be verified" dialog when that fails. The fix could not be tested on Linux. Test on Windows: connecting to a host by IP (NTLM, self-signed certificate) must now show the certificate dialog.
**Follow-up (design):** add a per-host or per-folder option "Require server authentication" (`ServerAuthenticationRequired`) for high-value hosts. Also consider Remote Credential Guard or Restricted Admin, which the library already supports, for ADM accounts.

### H2. Changing the master password left a `.bak` that still opens with the old password. FIXED
`src/Conduit.App/Services/DocumentSession.cs:60-80` and `src/Conduit.Core/Storage/ConnectionFile.cs` (`ChangePasswordAsync`, `WriteAtomicAsync`). Every save keeps `<file>.bak`. A password change is itself a save, so its `.bak` was the previous version, still encrypted with the old password.

**Abuse scenario:** a colleague saw the master password, so Reinder changes it. The `.cdx` and its `.bak` sit in OneDrive or on a share. Anyone with the old password and access to the folder opens `.bak` and gets every credential as it was just before the change. The usual remedy for a leaked password silently fails.

**Fix (applied):** new public `ConnectionFile.BackupPath(path)` and `ConnectionFile.DeleteBackup(path)`. `ConnectionFile.ChangePasswordAsync` (line 76) and `DocumentSession.ChangePasswordAsync` (line 79) delete the backup after a successful re-encryption. If the delete fails, the error reaches the existing "save failed" alert with the `.bak` path. Tests: `ChangePassword_removes_the_backup_with_the_old_password`, `DeleteBackup_without_backup_is_a_no_op`.
**Residual risk:** cloud sync version history (OneDrive or SharePoint "previous versions") can still hold old versions. That cannot be fixed in code. Tell users to rotate the stored secrets too when the master password has leaked.

---

## Medium

### M1. A hostile file's KDF parameters could exhaust memory and CPU. FIXED (the caps were already flagged)
`src/Conduit.Core/Storage/ConnectionFile.cs:25-39, 207-214`. A `.cdx` or master export from a colleague is untrusted input. Argon2 runs before the password can be checked, so the header decides the cost. The old caps (m ≤ 4 GiB, t ≤ 100, p ≤ 64) allowed a 4 GiB allocation with 100 passes: minutes of CPU, or an `OutOfMemoryException` that kills the app with unsaved edits. Files were also read whole with no size limit.

**Abuse scenario:** a crafted "Acme master.cdx" sent by mail. The import dialog asks for the password, the user types anything, and the process grows to 4 GiB and hangs or crashes.

**Fix (applied):** m ≤ 1 GiB, t ≤ 10, p ≤ 16, and m×t ≤ 2 GiB. The default of 64 MiB×3 = 192 MiB leaves 10× headroom to raise the KDF later. Files over 256 MiB (`MaxFileLength`) are refused before they are read. Tests: `Hostile_kdf_params_are_rejected_before_hashing` (9 cases, each must fail within 2 s without running Argon2), `Kdf_caps_leave_room_above_the_default`, `Oversized_file_is_rejected_without_reading_it`. The worst case a header can now force is about 1 GiB and a few seconds.

### M2. "Update from master" silently changes the address, protocol and gateway of hosts that use your own credentials. OPEN, decision for Reinder
`src/Conduit.Core/Sharing/MasterExport.cs:88-129` and `src/Conduit.App/ViewModels/MainViewModel.cs:317-320`. The master's tree replaces the local tree, and local secrets are kept by slot id. The confirm dialog only says "folders and hosts are added, updated or removed". It does not show what changed.

**Abuse scenario:** the master file is altered, by a malicious or compromised colleague or by someone who knows the export password and can write to the share. The attacker changes host `lnx-db01` to `Address = 203.0.113.9`, or enables a folder gateway `rdg.evil.example` with `UseConnectionCredentials = true`. After the colleague's next update, a double-click sends their stored ADM password to the attacker. For SSH the password arrives in plaintext (the host key prompt for an "unknown" host is easily clicked through). For RD Gateway the attacker gets an NTLM exchange.

**Fix (advice):** before applying, show a diff of security-relevant changes per node: Address, Port, Protocol, Gateway (mode, host, `UseConnectionCredentials`), and credential mode/slot. Highlight nodes whose credentials resolve to a slot that holds a secret, and require an explicit confirm for those. Optionally pin changed hosts so their stored credentials are not used until the user confirms once. This is a UI and model change, so I did not apply it.

### M3. Updates trust whatever is published on the GitHub releases. OPEN, decision for Reinder
`src/Conduit.App/Services/VelopackUpdateService.cs:87-90` (TODO(SecPiet)). Velopack checks the package hash against `releases.<channel>.json`, but both files come from the same GitHub release. Integrity therefore depends only on GitHub TLS plus whoever can publish a release (repo collaborators, CI tokens, a leaked PAT). Conduit runs on admin laptops that hold domain-admin credentials, so a malicious update gives an attacker all of them.
**Channel and downgrade:** these are correct. `AllowDowngrade` only applies when the installed package came from another channel (`VelopackUpdateService.cs:46-49`), and a re-check runs when the channel changed between check and install (`:80`). Nobody can force a downgrade within Production.

**Fix (advice):** (1) Authenticode-sign the releases (`vpk pack --signParams` or `--azureTrustedSignFile`). Windows SmartScreen and Defender then attribute the binaries. (2) Optionally verify, in `DownloadAndRestartAsync`, that the downloaded package's main executable is signed by the expected certificate before `ApplyUpdatesAndRestart`, or sign `releases.*.json` with an Ed25519 key embedded in the app. (3) Repo hygiene: MFA, branch protection, and a release workflow with minimal token scopes and pinned action SHAs.

### M4. A host key of a different type is shown as "unknown" instead of a mismatch. OPEN
`src/Conduit.Core/Model/KnownHosts.cs:37-44` (documented in CONTRACT "Known SSH hosts"). If `ssh-ed25519` is stored for `lnx01:22` and a MITM offers an `ssh-rsa` or `ecdsa` key, the user gets the calm "first connection" prompt with "Trust" as the default button, not the red "key changed" warning.

**Abuse scenario:** an active MITM on an SSH host the user has used for months. The user thinks "odd, it forgot the key" and presses Enter. The password goes to the attacker.

**Fix (advice, small):** in `DocumentHostKeyStore.Check` (or in a new Core status), return the mismatch variant when another key type is already known for host and port, and show the stored type and fingerprint. "Replace key and connect" then adds the new type. OpenSSH warns in the same situation.

### M5. A crafted master file can crash the app (losing unsaved edits). FIXED (8ebf4a9: caught, localized alert)
`src/Conduit.App/ViewModels/MainViewModel.cs:320`. `UpdateFromMaster` throws `InvalidOperationException` when the file belongs to another master, and nothing catches it. With MVVM Toolkit's `AsyncRelayCommand` defaults it reaches the dispatcher and ends the process. `App.xaml.cs` has no `DispatcherUnhandledException` or `TaskScheduler.UnobservedTaskException` handler.

**Abuse scenario:** someone sends a master file with a different `MasterDocumentId`. Importing it kills Conduit, and unsaved edits are lost. This is availability only.

**Fix (advice):** catch `InvalidOperationException` there and show a localized "this file belongs to another master" alert (needs a new EN and NL string). Add a last-resort `DispatcherUnhandledException` handler that offers to save before exit. Do not log exception text that may contain host names to disk.

### M6. The terminal shows file-controlled text without stripping escape sequences. FIXED (8ebf4a9: control characters stripped)
`src/Conduit.App/Views/Sessions/SshSessionView.cs:65-66` (and the status lines). `Address` from the document is written into xterm.js as raw text. A master file can put ESC/OSC sequences in an address, for example to clear the screen or draw a fake "Password:" prompt, which the user would type into the remote shell. The impact is limited: xterm.js has no OSC 52 clipboard (the addon is not loaded), OSC 8 links cannot open anything because new windows, navigation and script dialogs are blocked, and nothing runs.

**Fix (advice):** strip C0/C1 control characters from file-sourced strings (address, host name) before `WriteText`. Optionally validate `Address` in Core as hostname or IP with no control characters.

---

## Low

- **L1. Argon2 lane memory is not wiped** (`ConnectionFile.cs:235`, TODO(SecPiet)). Konscious leaves its 64 MiB of lanes on the managed heap. Anyone who can read the process memory can recompute the key, but such an attacker already has the master password (`DocumentSession` keeps it as a `char[]`) and the decrypted model (managed strings, by design). The extra exposure is marginal.
  Alternatives evaluated:
  - **Isopoh.Cryptography.Argon2 2.0.0**: zeroes and VirtualLocks its `SecureArray`. Its licence is **CC BY 4.0**, which is unusual for code and needs attribution. The last release was 2023-08. Usable, but neither maintenance nor licence is ideal.
  - **NSec.Cryptography 26.4.0** (MIT, libsodium 1.0.22, maintained, released 2026-04): libsodium allocates the Argon2 memory outside the managed heap and releases it to the OS. However, libsodium supports only **p = 1**, and existing files use p = 2, so switching needs a format step: read p > 1 with Konscious, write new files with p = 1 and a higher m or t.
  - **Advice:** keep Konscious for now. If the residue should go, move to NSec with that migration. This is a design decision, so it is not applied.
- **L2. Secrets live in unwipeable places:** managed strings in the model (design), `SensitiveString`, then a BSTR in the RDP ActiveX (`RdpSessionView.cs:80-86`), and a `MemoryStream` copy of the SSH key (`SshSessionView.cs:276-278`). An attacker would need memory access as the same user. Accepted. Consider `PublicMode` for RDP on shared machines.
- **L3. Server-controlled text in the keyboard-interactive dialog** (`SshSessionView.cs:316-337`). A malicious SSH server can word its prompt as "Enter your Conduit master password". The dialog says "The server asks: …", and the text is plain WPF text, so no injection is possible. Optionally cap the length and add "(text from the server)" styling. The password heuristic (`:297`) only answers hidden prompts from the server the user is already authenticating to, which receives the password through the password method anyway. Accepted.
- **L4. A partial export leaks all host names through `KnownHosts`** (`MasterExport.cs:34`, `Cloner.cs:23`). An export of a subset of folders still carries every `host:port` and fingerprint in `KnownHosts`. Fix: when `FolderIds` is set, keep only the known hosts whose address and port match an exported SSH host.
- **L5. No auto-lock.** The file stays unlocked until the user locks or closes it. There is no idle timeout and no lock on a Windows session lock or suspend (`SystemEvents.SessionSwitch` / `PowerModeChanged`). Suggest an opt-in setting.
- **L6. Update token** (`UpdateToken.cs`). DPAPI CurrentUser plus an env var override is fine for one user. If the repo stays private, every colleague needs a token, so use a fine-grained PAT that is read-only (Contents: read) for this repo only, with an expiry. Never use a classic `repo` token, which also grants push.
- **L7. Master password policy** is only "at least 10 characters" (`UnlockViewModel.cs:20`). The KDF (Argon2id 64 MiB, t=3, p=2) exceeds the OWASP minimums. Optionally add a strength meter (zxcvbn-style) and reject very common passwords.
- **L8. (FIXED in 8ebf4a9)** `.gitignore` does not exclude `*.cdx` / `*.cdx.bak` / `*.cdx.tmp`.** Add them so a developer cannot commit a real (encrypted) connection file by accident.

## Checked and found OK

- **Crypto:** AES-256-GCM with a fresh 16-byte salt and 12-byte nonce per save (a new key every save, so nonce reuse is impossible). The whole header is in the AAD. A wrong key and tampering both throw `WrongPasswordException`. Key, password bytes and plaintext buffers are pinned and zeroed, and `SensitiveBufferWriter` avoids `ArrayPool`. The KDF of a loaded file cannot weaken later saves, because `SaveKdf` is always used for writing.
- **Deserialization:** source-generated System.Text.Json with no polymorphism and the default MaxDepth of 64 (deep nesting gives `CorruptFileException`). Names and notes are shown only through WPF text, never HTML. Duplicate ids in a hostile master cannot create cycles.
- **Export:** `StripSlot` clears Password, PrivateKeyPem and Passphrase. Inline credentials on hosts and folders (connection and gateway) become empty slots, and stale `Inline` data on non-Custom refs is dropped. The tests cover this.
- **.tmp/.bak ACLs:** they are created in the target folder and inherit its ACL, like the `.cdx` itself, and their content is encrypted. Nothing to fix beyond H2.
- **WebView2 terminal:** custom origin served from embedded resources, `default-src 'none'` CSP, navigation, new window, download and permission requests refused, web messages accepted only from the origin, DevTools only in DEBUG, autofill and password save off. The page has no clipboard access: copy and paste go through host messages that only our own script sends on a key or mouse gesture. No OSC 52 addon. Paste uses `term.paste` (bracketed paste aware).
- **SSH host key** check runs during key exchange, before any credential is sent. "Connect once" does not persist. On a mismatch, Cancel has focus and Enter does not accept.
- **Settings file** `%AppData%\Conduit\settings.json` holds no secrets (only the DPAPI-protected update token).
- **Logging:** the App has no logger, so nothing is written to disk. RoyalApps' configuration tracing only runs at Trace level with a logger, which Conduit does not provide.
- **Admin concept:** a single-user desktop app has no roles. Everyone who holds the master password is the "admin" of that file. Folder-based access control only becomes relevant with the planned connection server (Entra login). Design it there server-side, not with client-side file permissions.

## Decisions for Reinder

1. **M2:** should "Update from master" show a diff and ask for explicit confirmation when the address, gateway or protocol changes on hosts that use your stored credentials? (Recommended.)
2. **M3:** code signing for releases (certificate or Azure Trusted Signing, which costs money), and optionally a signature check in the updater.
3. **L1:** stay on Konscious, or move to NSec/libsodium (better memory hygiene, but p=1 needs a file format step)?
4. **H1 follow-up:** add a per-host "require server authentication" option and/or Remote Credential Guard / Restricted Admin for ADM accounts?
5. **L5:** auto-lock on idle or Windows lock: on by default, opt-in, or not at all?
