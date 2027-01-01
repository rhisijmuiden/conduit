<img src="brand/logo.svg" alt="Conduit logo" height="72">

# Conduit

**English** · [Nederlands](README.nl.md)

Remote connection manager for Windows. Keep all your RDP, SSH and VNC connections in one encrypted file, organised in folders, and open them side by side in tabs.

**[Download the latest version](https://github.com/rhisijmuiden/conduit/releases/latest)**: run `Conduit-prod-Setup.exe`, or use `Conduit-prod-Portable.zip` without installing.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/sessions.png">
  <img alt="Conduit with the folder tree on the left and RDP, VNC and SSH sessions in tabs" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/sessions.png">
</picture>

*All names and addresses in the pictures are made up. The pictures are made from the app again after every release.*

## What you can do with it

### Connect with RDP, SSH and VNC

- **RDP** with the Microsoft control that is part of Windows: follows the size of the tab, full screen, shared clipboard, local drives and printers, admin session.
- **RD Gateway** with its own credentials, separate from the server behind it.
- **SSH** with a modern terminal. Sign in with a password or a private key. Copy and paste with the usual shortcuts.
- **VNC** with view only, scale to fit, shared clipboard and Ctrl+Alt+Del. Conduit shows whether the connection is encrypted.
- All sessions open as tabs, mixed. **Ctrl+K** finds a host by name or address.

### Groups: everything that belongs together, one click apart

Put an application server and its database server in a group. Double-click the group and a bar below the tabs shows its connections: one click connects or switches, and **Connect all** opens them together. The tabs of a group stay next to each other. A connection keeps its place in the folders and can be in more than one group.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/groups.png">
  <img alt="The bar of the group Webshop below the tabs, with its three connections" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/groups.png">
</picture>

### Set credentials once, on the folder

Everything in a folder uses the credentials of that folder. A host can also have its own, pick another one from the vault, or ask every time you connect.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/credentials.png">
  <img alt="Credentials of a host: inherit from the folder, pick from the vault, ask at connect or only for this host" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/credentials.png">
</picture>

The properties of a folder show what each host in it inherits, for the sign-in and for the RD Gateway.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/gateway.png">
  <img alt="Folder properties with credentials from the vault and the RD Gateway" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/gateway.png">
</picture>

### Credential vault

Save an account under a name and use it in as many places as you like. When a password changes, you change it in one place.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/vault.png">
  <img alt="The credential vault with a list of named credentials and an editor" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/vault.png">
</picture>

### Share connections without sharing passwords

**Export without credentials** makes a master file for a colleague: folders, hosts and groups are in it, passwords and SSH keys never are. Your colleague fills in their own. Notes are included unless you turn them off, so keep passwords out of them.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/export.png">
  <img alt="Export window that shows what goes into the master file and what never does" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/export.png">
</picture>

Did the master file change? **Update from master file** first shows what changes, and warns when a saved password would go to another server. Your own credentials stay as they are.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/update-overview.png">
  <img alt="Overview of the changes before an update from a master file" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/update-overview.png">
</picture>

### Safe by default

- The connection file is encrypted with AES-256-GCM. The key comes from your master password through Argon2id. Nobody can recover a lost master password.
- Conduit locks itself when Windows locks or sleeps, and after 15 minutes without activity. Open sessions are back after you unlock.
- Conduit remembers the SSH host key and warns when it changes.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/lock.png">
  <img alt="Lock screen that asks for the master password" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/lock.png">
</picture>

### Make it yours

Dark and light theme, and English or Dutch. You switch both from the title bar, without a restart.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/settings.png">
  <img alt="Settings page with theme, language, locking and update channel" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/settings.png">
</picture>

### Update from the app

The **Info** button shows your version, checks for a new one and installs it. You choose between the production channel and the test channel, which gets new builds first.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/light/updates.png">
  <img alt="Info window with the version, the update channel and the update check" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/en/dark/updates.png">
</picture>

## Keyboard shortcuts

| Keys | What it does |
|---|---|
| Ctrl+K | Find a host and connect |
| Ctrl+Tab, Ctrl+Shift+Tab | Next or previous session |
| Ctrl+W | Close the session |
| Ctrl+S | Save the connection file |
| Ctrl+L | Lock |

While a VNC screen has the keyboard, these go to the remote computer, except Ctrl+Tab.

## Good to know

- Conduit needs 64-bit Windows. SSH and VNC also need the Microsoft Edge WebView2 Runtime, which Windows 11 already has.
- The installer is not signed yet, so Windows can show a SmartScreen warning.
- In development: an optional [connection server](docs/SERVER.md) to share folders with your team, with Entra ID sign-in. You can try it, but it is not ready for daily use.

## For developers

.NET 10 and WPF. `dotnet test Conduit.slnx` builds and tests everything; the tests of the app itself only run on Windows.

- [Plan](docs/PLAN.md), [technical contract](docs/CONTRACT.md), [brand](brand/BRAND.md)
- Branches: `main` = production, `test` = test channel. Every push to one of them makes a release.
- The pictures come from [ScreenshotTests.cs](tests/Conduit.App.Tests/ScreenshotTests.cs).

## License

Copyright (C) 2026 Reinder Halewijn. Conduit is open source under the [GNU AGPL, version 3 only](LICENSE), with one [additional permission](ADDITIONAL_PERMISSIONS.md) for the Microsoft runtime components it needs. You may use, change and share it. If you distribute a changed version, or offer one to others over a network, you must publish its source code under the same license.
