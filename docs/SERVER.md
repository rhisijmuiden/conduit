# Conduit server

Gives colleagues one shared set of folders, hosts and RD Gateway settings. Everyone signs in with Microsoft Entra ID and
sees only the folders their groups may see. **The server never holds a password or key**: everyone fills in their own
accounts in Conduit. In this version the folders and access rights are loaded with commands on the server.

**Quick start** on Debian 13 or Ubuntu 24.04, for example in a Proxmox container: clone this repository and run
`install/install-server.sh conduit.example.com` as root. It installs PostgreSQL and .NET, builds the server and runs it as a
service with the settings page on. Run it again after `git pull` to update. It starts with a self-signed certificate:
replace `/etc/conduit/https.pem` and `https.key`, because Conduit refuses a certificate the PC does not trust. After that only
step 1 and the settings page (step 3) are left.

Needs the ASP.NET Core 10 runtime and PostgreSQL 14 or newer (tested with 16).

## 1. Entra ID

Create one app registration (single tenant). Conduit and the server share it.

| Where | What |
|---|---|
| Expose an API | Application ID URI `api://<client id>`, scope `access_as_user` (admins and users) |
| Manifest | `requestedAccessTokenVersion` = `2`. Without it every sign-in ends in 401 |
| API permissions | Microsoft Graph, **application** permissions `User.ReadBasic.All` and `GroupMember.Read.All`, with admin consent |
| Certificates & secrets | A certificate (preferred) or a client secret. The server uses it to look up group membership |
| Authentication | Mobile and desktop applications: redirect URIs `ms-appx-web://Microsoft.AAD.BrokerPlugin/<client id>` (Windows sign-in) and `http://localhost` (sign-in through the browser, when Windows sign-in is not available) |

The settings page (below) shows these values ready to copy. Write down the **object id** of every group you want to give
access.

Groups are looked up in Microsoft Graph, including nested groups. An answer is used for at most 5 minutes, so removing
someone from a group takes effect within 5 minutes. Someone whose account is disabled in Entra ID can still read until
their sign-in expires, usually within 60 to 90 minutes. Remove them from the groups too to stop it at once. If Graph does not answer, access is refused; colleagues keep working
with the folders they already have in Conduit.

## 2. Database

```sql
create role conduit login password '...';
create database conduit owner conduit;
```

The server creates and updates its own tables when it starts.

## 3. Configuration

Settings come from `appsettings.json` next to the program, then the JSON file named in the environment variable
`CONDUIT_CONFIG`, then environment variables (`Entra__TenantId` for `Entra:TenantId`); the last one wins. Keep secrets in
a file that only the service account can read, not in the program folder. A wrong or missing setting stops the server
with a message that names the setting; with the settings page on, wrong Microsoft settings are logged as a warning instead.

**Settings page.** Set `Server:SettingsFile` to a path the service account can write, for example
`/var/lib/conduit/settings.json`. The tenant, app registration, client secret and administrator group are then set in the
browser: run `Conduit.Server setup-code` on the server, open `https://<server>/admin/` and enter the code. The code works
once, for 15 minutes; the page stays open for an hour. The server tries the settings on Microsoft before it saves them,
and uses them at once. Until they are set, colleagues get "not set up yet". The page is there for everyone who can reach the server, but
opens only with a code. The file holds the client secret and is readable for the service account only: include it in backups
you protect. It wins over the other files, environment variables win over it.

Without `Server:SettingsFile` there is no page and all settings come from the files:

```json
{
  "Server": { "Name": "Acme" },
  "ConnectionStrings": { "Conduit": "Host=127.0.0.1;Database=conduit;Username=conduit;Password=..." },
  "Entra": {
    "TenantId": "00000000-0000-0000-0000-000000000001",
    "ClientId": "00000000-0000-0000-0000-000000000002",
    "AdminGroupId": "00000000-0000-0000-0000-000000000003",
    "CertificatePath": "/etc/conduit/entra.pem",
    "CertificateKeyPath": "/etc/conduit/entra.key"
  },
  "Kestrel": {
    "Endpoints": {
      "Https": {
        "Url": "https://*:443",
        "Certificate": { "Path": "/etc/conduit/https.pem", "KeyPath": "/etc/conduit/https.key" }
      }
    }
  }
}
```

| Setting | |
|---|---|
| `Server:Name` | Name that colleagues see. Default `Conduit` |
| `Server:SettingsFile` | Optional. File that the settings page writes; turns the page on |
| `Server:BehindTlsProxy` | `true` allows plain HTTP on other addresses than localhost, because a reverse proxy handles HTTPS. Only on a network you trust. The proxy must send `X-Forwarded-Proto`; requests that did not come in over HTTPS are refused |
| `Server:ProxyAddresses` | List of IP addresses of that proxy. Needed when it runs on another machine; otherwise every request is refused |
| `ConnectionStrings:Conduit` | PostgreSQL connection string |
| `Entra:TenantId`, `Entra:ClientId` | From the app registration |
| `Entra:AdminGroupId` | Optional. A security group; the settings page refuses others, because users can make those themselves. Members manage, and see, everything |
| `Entra:CertificatePath` | PEM file with `Entra:CertificateKeyPath`, or a PFX file with optional `Entra:CertificatePassword` |
| `Entra:ClientSecret` | Instead of a certificate |
| `Kestrel:Endpoints` | Addresses and the HTTPS certificate. Without it the server only listens on localhost |

## 4. Commands

Without arguments the program runs the server. Commands use the same configuration (only the database part) and can run
while the server is running.

```
Conduit.Server setup-code
Conduit.Server import <file.cdx> [--usernames] [--notes] [--replace]
Conduit.Server grant <folder> <group id> <connect|edit|manage>
Conduit.Server revoke <folder> <group id>
Conduit.Server grants
```

**`import`** replaces the folders and hosts with those of a Conduit file. It asks for the master password of the file, or
reads the first line of the input when that is redirected. Passwords and keys are left out; accounts become empty names.
- `--usernames` also stores user names and domains.
- `--notes` also stores notes. Everyone with access to a folder can read them, so check first that they hold no passwords.
- `--replace` is needed for another file than the one that was imported before, and for a file that is itself linked to a server.
- Access rights stay on folders that still exist. Rights on removed folders are deleted and listed.

**`grant`** gives a group access to a folder and everything below it. `<folder>` is a path such as `"/Acme/Servers"`, `/`
for everything, or a folder id when two folders have the same path. The highest level wins; there is no deny. In this
version all levels only read.

**Protect this server like a domain controller.** It holds no passwords, but it decides where colleagues connect to.
Conduit shows a colleague where an account goes before its first use, asks them to check a changed destination or gateway,
a renamed account and every new SSH host key, and signs
in to a new server address only after a click. Tell colleagues to type only the address you gave them: a false server can
pass on their sign-in and read the folders they may see.

Colleagues see the names of the folders above a folder they have access to, plus the account names and gateway settings that
their hosts inherit from there.

The exit code is 0 when done, 1 when it failed and 2 for wrong use.

## API

| Call | Sign-in | Answer |
|---|---|---|
| `GET /healthz` | no | 200, or 503 when the database does not answer |
| `GET /api/v1/info` | no | Name, version, and where to sign in |
| `GET /api/v1/connections` | yes | The visible folders, with an `ETag` |

Errors are `application/problem+json`. 401: no valid sign-in. 403 `no_access`. 429: more than 60 requests a minute by one
user, or 300 from one address. 503 `groups_unavailable`, `database_unavailable` or `not_configured`.

To see why a sign-in is refused, set `Logging:LogLevel:Microsoft.AspNetCore.Authentication` to `Information` for a while.

## Tests

`dotnet test tests/Conduit.Server.Tests`. The database tests need `CONDUIT_TEST_DB`, a connection string of a PostgreSQL
server where they may create databases, for example `Host=127.0.0.1;Username=postgres`. Without it they are skipped, or
fail when `CI_REQUIRE_DB=1`.
