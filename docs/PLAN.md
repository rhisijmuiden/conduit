# Conduit plan

1. **Sketch and name** – interface sketch, new brand, this repository (main = production, test = test channel).
2. **Standalone Windows client (v1)** – .NET + WPF with a Fluent style.
   - Left folder tree, sessions as mixed tabs on the right (RDP, SSH, VNC).
   - RDP through the Microsoft RDP control, with RD Gateway and separate gateway credentials.
   - SSH through SSH.NET with a modern terminal; VNC.
   - Credentials on folders (inherited), per-host override or picked from the vault.
   - Connection file encrypted with AES-256-GCM, key from the master password (Argon2id).
   - File menu: new, open, save, save as, change master password, lock, import.
   - Export without credentials: shareable master file with named empty credential slots; secrets never exported; "update from master file" keeps the colleague's own credentials.
   - Light and dark theme, quick EN/NL switch, Info button with version, update check and in-app update (production/test channel).
3. **Connection server (v2)** – ASP.NET Core + PostgreSQL, Entra ID sign-in, folder access per Entra group, client switches between standalone and server. Runs as a container on Proxmox.
4. **Security and release** – full security review, signed installer, build pipeline for production and test.

Not in scope for this app: own SMTP server, FTP/FTPS/SCP backup.
