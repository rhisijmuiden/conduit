# Connection server step 1 (sign in and read) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** A colleague signs in with Entra ID and sees, in Conduit, exactly the server folders their groups may see.

**Architecture:** `Conduit.Core/Remote` holds the wire format, shared by both sides. `Conduit.Server` (minimal API) stores the tree in PostgreSQL and filters it per user. The App links a `.cdx` to a server and refreshes it with the existing master-file update.

**Tech Stack:** .NET 10, ASP.NET Core, Npgsql, JwtBearer, MSAL.NET (+ Broker/WAM), xunit.v3.

**Spec:** `docs/superpowers/specs/2026-12-29-connection-server-design.md`

## Global Constraints
- No secret may reach the server or be stored by it. No password, key or token in logs or error texts.
- Warnings are errors. Follow `docs/CONTRACT.md`. UI text only through `Strings.resx` (EN) and `Strings.nl.resx` (NL).
- HTTPS only; `http://` is accepted by the client for `localhost` only.
- The repository is public: no real tenant, customer or host names, also not in tests.
- Dependencies must be compatible with AGPL-3.0-only.

## API (contract between the tasks)
JSON through `RemoteJson` (camelCase, enums as strings).

| Call | Auth | Answer |
|---|---|---|
| `GET /healthz` | none | `200` when the database answers, else `503` |
| `GET /api/v1/info` | none | `ServerInfo` |
| `GET /api/v1/connections` | bearer | `200 RemoteConnections` + `ETag`; `304` on `If-None-Match`; `Cache-Control: private, no-store` |

`401` no or invalid token; `403` signed in, but no access to any folder; `503` groups or database cannot be checked. Errors are `application/problem+json` with a `code`: `no_access`, `groups_unavailable`, `database_unavailable`.

Token: issuer and `tid` of the configured tenant, audience = the API client id, `scp` contains `access_as_user` (app-only tokens refused), user = `oid`.

## Review Focus
1. A user in no group at all: `403`, never an empty or full tree.
2. A host under a hidden folder that inherits account or gateway: connects exactly as in the full tree.
3. Access removed: the folder disappears at the next refresh; the colleague's own accounts stay.
4. Server or Microsoft unreachable while opening a linked file: the file opens at once and connecting works.
5. A linked server that suddenly reports another tenant, client id or document: refused with a clear message, no sign-in.

### Task 1: Wire format (`src/Conduit.Core/Remote`, `Model/ServerLink.cs`)
- [x] `ServerInfo`, `RemoteAccount`, `RemoteConnections`, `RemoteJson`, `ServerLink` on `ConnectionDocument`, `ServerSync`; tests in `RemoteTests.cs`.

### Task 2: Server (`src/Conduit.Server`, `tests/Conduit.Server.Tests`)
**Produces:** the API above and the commands `import`, `grant`, `revoke`, `grants`.
- [x] `AccessFilter.Filter(RemoteConnections all, IReadOnlyCollection<FolderGrant> grants, IReadOnlySet<Guid> groups, bool isAdmin) : RemoteConnections?` (null = no access). Tests: highest level wins, subtree, siblings hidden, notes and hosts of ancestors hidden, only referenced accounts and matching known hosts, and for every visible host the resolver gives the same result as on the full tree (random trees).
- [x] PostgreSQL store with embedded, numbered SQL migrations under an advisory lock; import replaces the tree in one transaction and keeps grants of folders that still exist.
- [x] Entra token validation, Graph group check (20 ids per call, 5 minute cache, certificate or secret), endpoints, HTTPS/headers/rate limit. Tests run with a local signing key and a fake group source.
- [x] Commands: `import <file.cdx> [--usernames] [--notes]` (password asked or from stdin; secrets stripped with `MasterExport.CreateShareable`), `grant <folder path> <group id> <connect|edit|manage>`, `revoke <folder path> <group id>`, `grants`.
- [x] `docs/SERVER.md`: configuration, Entra app registration, commands. CI job on Linux with PostgreSQL.

### Task 3: Client (`src/Conduit.App`)
**Consumes:** `Conduit.Core.Remote`, the API above.
- [x] `IServerClient` (`GetInfoAsync`, `GetConnectionsAsync`) over `HttpClient`; `IServerSignIn` with an MSAL + WAM implementation.
- [x] Start screen: **Connect to server** -> address -> sign in -> choose a master password -> linked file.
- [x] Opening a linked file shows the last tree at once and refreshes in the background; status bar shows server, state, last refresh, and Refresh / Sign in.
- [x] Changes that need a review go through `UpdateOverviewWindow`; others are applied silently.
- [x] Server folders and hosts are read-only; own accounts are filled in through the vault or at the first connection.

### Task 4: Optimise and security review
- [ ] Measure a refresh with 5,000 hosts; review of all changed code; `docs/CONTRACT.md` updated.
