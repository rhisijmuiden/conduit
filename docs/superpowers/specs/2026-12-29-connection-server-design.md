# Connection server design

Approved by Reinder on 2026-12-29. The readable (Dutch) version is the design document in the project; this file is the version to build from.

## Intent
Colleagues share one set of folders, hosts and RD Gateway settings. The server stores connections and configuration only. **Credentials come from the client: every colleague uses their own accounts, which never leave their PC.** Standalone files keep working without a server.

## Goals
- Sign in with Microsoft Entra ID; see only the folders your Entra group may see.
- RD Gateway settings come from the folders on the server. A gateway can use the connection's account or a separate, named account; the colleague fills in both.
- Connecting works when the server is down.

## Non-goals
Passwords on the server, proxying sessions, session recording, several tenants on one server, own SMTP server, FTP backup.

## Approaches considered
| | Trade-off |
|---|---|
| Shared passwords encrypted on the server | Easiest to use, but a hacked server gives them away |
| **Own accounts only (chosen by Reinder)** | Everyone fills in their accounts once; nothing to steal on the server |
| End-to-end encrypted shared passwords | Adding someone to a group is not enough to give access |

## How it works
- **Client:** a colleague's file is an ordinary `.cdx` with a link to a server. The server's tree is the *master* of that file: a refresh is `MasterExport.UpdateFromMaster`, so accounts are kept by slot id and a changed destination goes through the existing update overview before a stored credential is used there. This also gives offline use, the master password and auto-lock for free.
- **Accounts on the server** are names (slots): id, name, kind, and optionally username and domain. The wire format has no field for a secret, and both sides refuse a tree with inline credentials.
- **Access:** an Entra group gets a level on a folder: `Connect` < `Edit` < `Manage`. It applies to the whole subtree. Levels add up (highest wins); there is no deny. The admin group manages everything.
- **Folders above** an accessible folder are sent as a name, plus only those credential and gateway settings that a visible host really inherits. A visible host must resolve exactly as in the full tree.
- **Groups** are checked with Microsoft Graph (`checkMemberGroups`, transitive), cached for at most 5 minutes. When Graph fails, access is refused, never guessed.
- **Server:** ASP.NET Core + PostgreSQL in one LXC container on Proxmox, HTTPS only, reachable on LAN and VPN. No Docker.
- **Notes** on folders and hosts are readable for everyone with access to the folder.

## Build order
1. Sign in and read (this plan). Trees and access rights are loaded with server commands.
2. Own accounts: linking UI polish, per-destination confirmation outside updates. **Release condition: colleagues get no server before this is done.** Until then an account that is filled in on the Vault page can go to hosts whose address was never shown.
3. Editing from Conduit, conflicts, moving an own file to the server.
4. Admin page, log, updates with signature check, Proxmox installation.
5. Security review, then colleagues.
