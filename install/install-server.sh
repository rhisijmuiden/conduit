#!/usr/bin/env bash
# Installs or updates the Conduit server on Debian 13 or Ubuntu 24.04, from this checkout. Run as root; safe to run again.
#   install/install-server.sh [name or IP address colleagues use, default: this machine]
# Existing settings, certificates and data are kept.
set -euo pipefail
cd "$(dirname "$0")/.."
[ "$(id -u)" = 0 ] || { echo "Run this as root." >&2; exit 1; }

address="${1:-$(hostname -f)}"
[[ "$address" =~ ^[A-Za-z0-9.:-]+$ ]] || { echo "Not a name or IP address: $address" >&2; exit 1; }
app=/opt/conduit-server
etc=/etc/conduit
export DEBIAN_FRONTEND=noninteractive DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

echo "== Packages"
. /etc/os-release
apt-get update -qq
apt-get install -y -qq ca-certificates curl openssl postgresql >/dev/null
if [ ! -e /etc/apt/sources.list.d/microsoft-prod.list ] && ! apt-cache show dotnet-sdk-10.0 >/dev/null 2>&1; then
  deb="$(mktemp --suffix=.deb)"
  curl -fsSL "https://packages.microsoft.com/config/$ID/$VERSION_ID/packages-microsoft-prod.deb" -o "$deb"
  dpkg -i "$deb" >/dev/null
  rm -f "$deb"
  apt-get update -qq
fi
apt-get install -y -qq dotnet-sdk-10.0 >/dev/null

echo "== Program"
rm -rf "$app.new"
dotnet publish src/Conduit.Server -c Release -o "$app.new" -v quiet
id conduit >/dev/null 2>&1 || useradd --system --home-dir /var/lib/conduit --shell /usr/sbin/nologin conduit

echo "== Database"
systemctl enable --now postgresql >/dev/null 2>&1
as_postgres() { runuser -u postgres -- psql -v ON_ERROR_STOP=1 -qtA -c "$1" </dev/null; }
# No password: PostgreSQL trusts the Linux account on its local socket.
[ "$(as_postgres "select 1 from pg_roles where rolname = 'conduit'")" = 1 ] || as_postgres "create role conduit login"
[ "$(as_postgres "select 1 from pg_database where datname = 'conduit'")" = 1 ] || as_postgres "create database conduit owner conduit"

echo "== Settings"
install -d -m 0750 -o root -g conduit "$etc"
if [ ! -e "$etc/https.pem" ]; then
  if [[ "$address" =~ ^[0-9.]+$ || "$address" == *:* ]]; then san="IP:$address"; else san="DNS:$address"; fi
  (umask 077; openssl req -x509 -newkey rsa:3072 -nodes -days 800 -subj "/CN=$address" -keyout "$etc/https.key" -out "$etc/https.pem" \
    -addext "subjectAltName=$san" -addext "basicConstraints=critical,CA:FALSE" -addext "keyUsage=critical,digitalSignature,keyEncipherment" \
    -addext "extendedKeyUsage=serverAuth" 2>/dev/null)
  echo "Made a self-signed certificate. Replace $etc/https.pem and https.key with a trusted one, or trust it on every PC."
fi
if [ ! -e "$etc/server.json" ]; then
  cat > "$etc/server.json" <<JSON
{
  "Server": { "SettingsFile": "/var/lib/conduit/settings.json" },
  "ConnectionStrings": { "Conduit": "Host=/var/run/postgresql;Database=conduit;Username=conduit" },
  "Kestrel": {
    "Endpoints": {
      "Https": { "Url": "https://*:443", "Certificate": { "Path": "$etc/https.pem", "KeyPath": "$etc/https.key" } }
    }
  }
}
JSON
fi
chown root:conduit "$etc"/server.json "$etc"/https.*
chmod 0640 "$etc"/server.json "$etc"/https.*

cat > /etc/systemd/system/conduit-server.service <<UNIT
[Unit]
Description=Conduit connection server
After=network-online.target postgresql.service
Wants=network-online.target postgresql.service

[Service]
User=conduit
Environment=CONDUIT_CONFIG=$etc/server.json DOTNET_CLI_TELEMETRY_OPTOUT=1
ExecStart=/usr/bin/dotnet $app/Conduit.Server.dll
Restart=always
RestartSec=5
StateDirectory=conduit
StateDirectoryMode=0700
UMask=0077
AmbientCapabilities=CAP_NET_BIND_SERVICE
CapabilityBoundingSet=CAP_NET_BIND_SERVICE
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=yes
PrivateTmp=yes
PrivateDevices=yes
ProtectKernelTunables=yes
ProtectControlGroups=yes
RestrictSUIDSGID=yes
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX AF_NETLINK

[Install]
WantedBy=multi-user.target
UNIT

cat > /usr/local/bin/conduit-server <<WRAPPER
#!/bin/sh
# Commands of the Conduit server, with its settings and account. A file to import is read by that account.
[ \$# -gt 0 ] || { echo "The server runs as a service: systemctl status conduit-server. For the commands: conduit-server --help" >&2; exit 2; }
exec runuser -u conduit -- env CONDUIT_CONFIG=$etc/server.json /usr/bin/dotnet $app/Conduit.Server.dll "\$@"
WRAPPER
chmod 0755 /usr/local/bin/conduit-server

echo "== Start"
systemctl stop conduit-server 2>/dev/null || true
rm -rf "$app.old"
[ ! -e "$app" ] || mv "$app" "$app.old"
mv "$app.new" "$app"
systemctl daemon-reload
systemctl enable conduit-server >/dev/null 2>&1
systemctl restart conduit-server
for _ in $(seq 30); do
  if [ "$(curl -ksS -m 5 https://localhost/healthz 2>/dev/null)" = ok ]; then
    echo "The server runs: https://$address/admin/ (get a code with: conduit-server setup-code)"
    exit 0
  fi
  sleep 1
done
echo "The server does not answer. Look at: journalctl -u conduit-server" >&2
exit 1
