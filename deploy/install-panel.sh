#!/usr/bin/env bash
# Installs or upgrades the OpenHost panel directly on a Linux server (systemd, no Docker).
# Run from the unpacked package:  sudo ./install-panel.sh --url https://panel.example.vn:8443
#
# Options
#   --url URL          Public URL users and agents use (required on first install)
#   --port N           HTTPS port (default 8443; 443 works too)
#   --cert PEM --key PEM   TLS certificate + key (default: a self-signed one is created)
#   --db-host H        PostgreSQL host (default: local; installs PostgreSQL if missing)
#   --db-name N --db-user U --db-password P   (defaults: openhost / openhost / random)
#   --admin-password P First admin password (default: random, printed once)
#   --no-start         Install files only, do not enable/start the service
# Upgrade: run it again from a newer package; settings in /etc/openhost/panel.env are kept.
set -euo pipefail

URL="" PORT="" CERT="" KEY="" DB_HOST="" DB_NAME="openhost" DB_USER="openhost" DB_PASS="" ADMIN_PASS="" START=1
while [ $# -gt 0 ]; do
  case "$1" in
    --url) URL="$2"; shift 2 ;;
    --port) PORT="$2"; shift 2 ;;
    --cert) CERT="$2"; shift 2 ;;
    --key) KEY="$2"; shift 2 ;;
    --db-host) DB_HOST="$2"; shift 2 ;;
    --db-name) DB_NAME="$2"; shift 2 ;;
    --db-user) DB_USER="$2"; shift 2 ;;
    --db-password) DB_PASS="$2"; shift 2 ;;
    --admin-password) ADMIN_PASS="$2"; shift 2 ;;
    --no-start) START=0; shift ;;
    -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "Run as root (sudo)." >&2; exit 1; }
HERE="$(cd "$(dirname "$0")" && pwd)"
[ -x "$HERE/panel/OpenHost.Panel" ] || { echo "Run this from the unpacked openhost-panel package." >&2; exit 1; }

APP=/opt/openhost-panel
DATA=/var/lib/openhost
CONF=/etc/openhost
ENVF=$CONF/panel.env
SVC=openhost-panel
rnd() { head -c 48 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c "$1"; }

id openhost >/dev/null 2>&1 || useradd --system --home-dir "$DATA" --shell /usr/sbin/nologin openhost
install -d -m 0750 -o openhost -g openhost "$DATA" "$DATA/downloads"
install -d -m 0750 -o root -g openhost "$CONF"

FIRST=0
if [ ! -f "$ENVF" ]; then
  FIRST=1
  [ -n "$URL" ] || { echo "--url is required on first install (e.g. https://panel.example.vn:8443)" >&2; exit 2; }
  PORT="${PORT:-8443}"
  DB_PASS="${DB_PASS:-$(rnd 24)}"
  ADMIN_PASS="${ADMIN_PASS:-$(rnd 16)}"

  # PostgreSQL: local install + database unless --db-host was given.
  if [ -z "$DB_HOST" ]; then
    DB_HOST=localhost
    if ! command -v psql >/dev/null 2>&1; then
      if command -v apt-get >/dev/null; then DEBIAN_FRONTEND=noninteractive apt-get install -y -q postgresql
      elif command -v dnf >/dev/null; then dnf install -y -q postgresql-server && postgresql-setup --initdb
      else echo "Install PostgreSQL first, or pass --db-host." >&2; exit 1; fi
    fi
    (systemctl enable --now postgresql 2>/dev/null || service postgresql start) >/dev/null
    for _ in $(seq 1 20); do su - postgres -c "psql -qtAc 'select 1'" >/dev/null 2>&1 && break; sleep 1; done
    if ! su - postgres -c "psql -qtAc \"select 1 from pg_roles where rolname='$DB_USER'\"" | grep -q 1; then
      su - postgres -c "psql -qc \"create role \\\"$DB_USER\\\" login password '$DB_PASS'\""
    else
      su - postgres -c "psql -qc \"alter role \\\"$DB_USER\\\" password '$DB_PASS'\""
    fi
    su - postgres -c "psql -qtAc \"select 1 from pg_database where datname='$DB_NAME'\"" | grep -q 1 \
      || su - postgres -c "psql -qc \"create database \\\"$DB_NAME\\\" owner \\\"$DB_USER\\\"\""
  fi

  # TLS: given PEM files, or a self-signed certificate for the URL's host name.
  if [ -z "$CERT" ]; then
    HOST="$(echo "$URL" | sed -E 's#^https?://([^/:]+).*#\1#')"
    CERT=$CONF/tls.crt KEY=$CONF/tls.key
    if [ ! -f "$CERT" ]; then
      SAN="DNS:$HOST"; [[ "$HOST" =~ ^[0-9.]+$ ]] && SAN="IP:$HOST"
      openssl req -x509 -newkey rsa:2048 -nodes -days 825 -subj "/CN=$HOST" -addext "subjectAltName=$SAN" \
        -keyout "$KEY" -out "$CERT" 2>/dev/null
      echo "Created a self-signed certificate for $HOST (agents then need --insecure; use --cert/--key for a real one)."
    fi
  fi
  chown root:openhost "$CERT" "$KEY"; chmod 0640 "$CERT" "$KEY"

  umask 027
  cat > "$ENVF" <<ENV
# OpenHost panel settings (read by systemd). Restart after changes: systemctl restart $SVC
ASPNETCORE_URLS=https://+:$PORT
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_Kestrel__Certificates__Default__Path=$CERT
ASPNETCORE_Kestrel__Certificates__Default__KeyPath=$KEY
ConnectionStrings__Panel="Host=$DB_HOST;Database=$DB_NAME;Username=$DB_USER;Password=$DB_PASS"
Database__Provider=postgres
Panel__PublicUrl=$URL
Panel__DataDir=$DATA
Panel__Jwt__Key=$(rnd 48)
Panel__Bootstrap__AdminUsername=admin
Panel__Bootstrap__AdminPassword=$ADMIN_PASS
ENV
  chown root:openhost "$ENVF"; chmod 0640 "$ENVF"
fi

# Files: replace the app folder atomically, keep data and settings.
rm -rf "$APP.new" && cp -a "$HERE/panel" "$APP.new"
chown -R root:root "$APP.new"
if [ -d "$APP" ]; then rm -rf "$APP.old"; mv "$APP" "$APP.old"; fi
mv "$APP.new" "$APP"
install -m 0644 -o openhost -g openhost "$HERE"/agents/* "$DATA/downloads/"

cat > /etc/systemd/system/$SVC.service <<UNIT
[Unit]
Description=OpenHost panel
After=network-online.target postgresql.service
Wants=network-online.target

[Service]
User=openhost
Group=openhost
WorkingDirectory=$APP
EnvironmentFile=$ENVF
ExecStart=$APP/OpenHost.Panel
Restart=always
RestartSec=5
# Lets the panel listen on 443 without running as root.
AmbientCapabilities=CAP_NET_BIND_SERVICE
NoNewPrivileges=true
ProtectSystem=full
ProtectHome=true
PrivateTmp=true
ReadWritePaths=$DATA

[Install]
WantedBy=multi-user.target
UNIT

if [ "$START" = 1 ]; then
  systemctl daemon-reload
  systemctl enable "$SVC" >/dev/null
  systemctl restart "$SVC"
  PORT_NOW="$(sed -nE 's#^ASPNETCORE_URLS=https://\+:([0-9]+).*#\1#p' "$ENVF")"
  for _ in $(seq 1 30); do curl -fsk "https://127.0.0.1:$PORT_NOW/healthz" >/dev/null 2>&1 && break; sleep 1; done
  curl -fsk "https://127.0.0.1:$PORT_NOW/healthz" >/dev/null || { echo "Panel did not answer; see: journalctl -u $SVC -n 50" >&2; exit 1; }
fi

echo
echo "OpenHost panel $(cat "$HERE/VERSION" 2>/dev/null || echo) installed in $APP (data $DATA, settings $ENVF)."
[ "$START" = 1 ] && echo "Service: systemctl status $SVC · logs: journalctl -u $SVC -f"
if [ "$FIRST" = 1 ]; then
  echo "Open $URL and sign in as admin with password: $ADMIN_PASS"
  echo "(Change it after the first login. It is also in $ENVF.)"
fi
