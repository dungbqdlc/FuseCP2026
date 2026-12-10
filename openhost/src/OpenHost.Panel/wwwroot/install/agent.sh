#!/usr/bin/env bash
# Installs the OpenHost agent on a Linux server and enrolls it with the panel.
# Usage: curl -fsSL https://PANEL/install/agent.sh | sudo bash -s -- --panel https://PANEL --token TOKEN [options]
#
# Options:
#   --insecure            accept the panel's self-signed certificate
#   --role LIST           comma-separated: web, db, dns (or "all"). Installs and configures the
#                         services for these roles and writes providers.json. Debian/Ubuntu only.
#   --php LIST            PHP versions for the web role (default: the distribution's default, e.g. 8.3)
#   --email ADDR          Let's Encrypt account e-mail for the web role
#   --waf                 also install ModSecurity + OWASP CRS for nginx (web role)
#   --db-remote           let MariaDB accept network connections even when web runs on this server
#                         (always on for a db server without the web role)
#   --ns LIST             nameservers for new DNS zones, e.g. ns1.example.vn,ns2.example.vn (dns role)
#   --dns-listen LIST     addresses PowerDNS listens on (default: all, or the main IPv4 when
#                         systemd-resolved holds port 53 on 127.0.0.53)
#   --hosting-root DIR    with --role: folder for hosting accounts and website files
#                         (default /var/www/openhost), e.g. /data/hosting
#   --skip-packages       with --role: only write providers.json, install nothing
set -euo pipefail

PANEL="" TOKEN="" INSECURE="" ROLES="" PHP="" EMAIL="" WAF="" DB_REMOTE="" NS="" DNS_LISTEN="" SKIP_PKG="" HOSTING_ROOT=""
while [ $# -gt 0 ]; do
  case "$1" in
    --panel) PANEL="$2"; shift 2 ;;
    --token) TOKEN="$2"; shift 2 ;;
    --insecure) INSECURE="--insecure"; shift ;;
    --role|--roles) ROLES="$2"; shift 2 ;;
    --php) PHP="$2"; shift 2 ;;
    --email) EMAIL="$2"; shift 2 ;;
    --waf) WAF=1; shift ;;
    --db-remote) DB_REMOTE=1; shift ;;
    --ns) NS="$2"; shift 2 ;;
    --dns-listen) DNS_LISTEN="$2"; shift 2 ;;
    --skip-packages) SKIP_PKG=1; shift ;;
    --hosting-root) HOSTING_ROOT="${2%/}"; shift 2 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[ -n "$PANEL" ] && [ -n "$TOKEN" ] || { echo "--panel and --token are required" >&2; exit 2; }
if [ -n "$HOSTING_ROOT" ]; then
  [ -n "$ROLES" ] || { echo "--hosting-root needs --role (or set os.hostingRoot in providers.json yourself)" >&2; exit 2; }
  [[ "$HOSTING_ROOT" =~ ^/[A-Za-z0-9._/-]+$ && "$HOSTING_ROOT" != *..* ]] || { echo "--hosting-root must be an absolute path of letters, digits, . _ - /" >&2; exit 2; }
  case "$HOSTING_ROOT" in /|/etc|/etc/*|/usr|/usr/*|/bin|/bin/*|/sbin|/sbin/*|/boot|/boot/*|/proc|/proc/*|/sys|/sys/*|/dev|/dev/*|/root|/root/*|/var/lib/openhost-agent*)
    echo "--hosting-root $HOSTING_ROOT is a system folder; pick another" >&2; exit 2 ;; esac
fi
[ "$(id -u)" -eq 0 ] || { echo "Run as root (sudo)." >&2; exit 1; }

case "$(uname -m)" in
  x86_64) RID="linux-x64" ;;
  aarch64|arm64) RID="linux-arm64" ;;
  *) echo "Unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

BIN=/usr/local/bin/openhost-agent
DATA=/var/lib/openhost-agent
install -d -m 0700 "$DATA"

# ---------------------------------------------------------------- roles
WEB="" DB="" DNS=""
if [ -n "$ROLES" ]; then
  [ "$ROLES" = "all" ] && ROLES="web,db,dns"
  for r in ${ROLES//,/ }; do
    case "$r" in
      web) WEB=1 ;;
      db|mysql|mariadb) DB=1 ;;
      dns) DNS=1 ;;
      *) echo "Unknown role '$r' (expected web, db, dns)" >&2; exit 2 ;;
    esac
  done
  if [ -z "$SKIP_PKG" ] && ! command -v apt-get >/dev/null; then
    echo "--role installs packages on Debian/Ubuntu only. On this system install the services yourself," >&2
    echo "write $DATA/providers.json (see README) and run again without --role." >&2
    exit 1
  fi
fi

json_list() { # "a,b" -> "a", "b"
  local out="" x
  for x in ${1//,/ }; do out="$out${out:+, }\"$x\""; done
  printf '%s' "$out"
}

apt_install() {
  [ -n "$SKIP_PKG" ] && return 0
  if [ -z "${APT_UPDATED:-}" ]; then apt-get update -q; APT_UPDATED=1; fi
  DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$@"
}

setup_web() {
  if [ -z "$PHP" ]; then
    PHP=$(apt-cache depends php-fpm 2>/dev/null | grep -oE 'php[0-9]+\.[0-9]+-fpm' | head -1 | sed 's/^php//; s/-fpm$//')
    [ -n "$PHP" ] || { echo "Cannot detect the PHP version: pass --php 8.3" >&2; exit 1; }
  fi
  local pkgs=(nginx certbot pure-ftpd) v
  for v in ${PHP//,/ }; do
    pkgs+=("php$v-fpm" "php$v-cli" "php$v-mysql" "php$v-curl" "php$v-gd" "php$v-mbstring" "php$v-xml" "php$v-zip" "php$v-intl")
  done
  [ -n "$WAF" ] && pkgs+=(libnginx-mod-http-modsecurity modsecurity-crs)
  echo "Installing web services: nginx, PHP $PHP, Pure-FTPd, certbot${WAF:+, ModSecurity}..."
  apt_install "${pkgs[@]}"
  [ -n "$SKIP_PKG" ] && return 0

  # Pure-FTPd: virtual users from PureDB only, everyone chrooted.
  local conf=/etc/pure-ftpd/conf
  echo /etc/pure-ftpd/pureftpd.pdb > "$conf/PureDB"
  echo yes > "$conf/ChrootEveryone"
  echo no > "$conf/UnixAuthentication"
  echo no > "$conf/PAMAuthentication"
  echo yes > "$conf/NoAnonymous"
  ln -sf ../conf/PureDB /etc/pure-ftpd/auth/50pure
  [ -f /etc/pure-ftpd/pureftpd.passwd ] || { touch /etc/pure-ftpd/pureftpd.passwd; chmod 600 /etc/pure-ftpd/pureftpd.passwd; }
  pure-pw mkdb /etc/pure-ftpd/pureftpd.pdb -f /etc/pure-ftpd/pureftpd.passwd

  install -d -m 0755 "${HOSTING_ROOT:-/var/www/openhost}"
  systemctl enable --now nginx pure-ftpd >/dev/null 2>&1 || true
  systemctl restart pure-ftpd >/dev/null 2>&1 || true
  for v in ${PHP//,/ }; do systemctl enable --now "php$v-fpm" >/dev/null 2>&1 || true; done
}

setup_db() {
  echo "Installing MariaDB..."
  apt_install mariadb-server
  [ -n "$SKIP_PKG" ] && return 0
  if [ -z "$WEB" ] || [ -n "$DB_REMOTE" ]; then
    # Web servers elsewhere connect over the network; accounts are created only for their IPs.
    printf '[mysqld]\nbind-address = 0.0.0.0\n' > /etc/mysql/mariadb.conf.d/60-openhost.cnf
    echo "MariaDB now listens on port 3306 for all addresses: allow it in the firewall only from your web servers."
  fi
  systemctl enable mariadb >/dev/null 2>&1 || true
  systemctl restart mariadb >/dev/null 2>&1 || true
}

PDNS_KEY="" PDNS_PORT=8081
setup_dns() {
  echo "Installing PowerDNS (SQLite backend, HTTP API on 127.0.0.1)..."
  apt_install pdns-server pdns-backend-sqlite3 sqlite3
  local d=/etc/powerdns existing
  existing=$(grep -hs '^api-key=' "$d/pdns.conf" "$d"/pdns.d/*.conf | tail -1 | cut -d= -f2- || true)
  if [ -n "$existing" ]; then
    # Already configured (by us or by hand): keep it, reuse its API key.
    PDNS_KEY="$existing"
    PDNS_PORT=$(grep -hs '^webserver-port=' "$d/pdns.conf" "$d"/pdns.d/*.conf | tail -1 | cut -d= -f2- || true)
    PDNS_PORT=${PDNS_PORT:-8081}
    return 0
  fi
  PDNS_KEY=$(head -c 32 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 32)
  [ -n "$SKIP_PKG" ] && return 0

  local db=/var/lib/powerdns/pdns.sqlite3
  if [ ! -s "$db" ]; then
    sqlite3 "$db" < /usr/share/pdns-backend-sqlite3/schema/schema.sqlite3.sql
    chown pdns:pdns "$db"
  fi
  if [ -z "$DNS_LISTEN" ]; then
    DNS_LISTEN="0.0.0.0"
    # Listen on IPv6 only where the host has it: pdns stops at start if it cannot bind "::".
    ip -6 addr show scope global 2>/dev/null | grep -q inet6 && DNS_LISTEN="0.0.0.0, ::"
    if ss -lunH 2>/dev/null | grep -qE '127\.0\.0\.5[34](%[^:]+)?:53 '; then
      DNS_LISTEN=$(ip -4 route get 1.1.1.1 2>/dev/null | grep -oP 'src \K[0-9.]+' || echo 127.0.0.1)
      echo "systemd-resolved holds 127.0.0.53:53, PowerDNS will listen on $DNS_LISTEN (change with --dns-listen)."
    fi
  fi
  [ -f "$d/pdns.d/bind.conf" ] && mv "$d/pdns.d/bind.conf" "$d/pdns.d/bind.conf.disabled"
  install -d "$d/pdns.d"
  grep -q '^include-dir=' "$d/pdns.conf" 2>/dev/null || echo "include-dir=$d/pdns.d" >> "$d/pdns.conf"
  cat > "$d/pdns.d/openhost.conf" <<CONF
launch=gsqlite3
gsqlite3-database=$db
local-address=$DNS_LISTEN
api=yes
api-key=$PDNS_KEY
webserver=yes
webserver-address=127.0.0.1
webserver-port=$PDNS_PORT
webserver-allow-from=127.0.0.0/8
CONF
  chmod 640 "$d/pdns.d/openhost.conf"; chgrp pdns "$d/pdns.d/openhost.conf" 2>/dev/null || true
  systemctl enable pdns >/dev/null 2>&1 || true
  systemctl restart pdns >/dev/null 2>&1 || true
}

write_providers() {
  local f="$DATA/providers.json" parts=() web_extra=""
  [ -n "$HOSTING_ROOT" ] && parts+=("  \"os\": { \"hostingRoot\": \"$HOSTING_ROOT\" }")
  if [ -n "$WEB" ]; then
    [ -n "$WAF" ] && web_extra=', "waf": { "enabled": true }'
    parts+=("  \"nginx\": { \"enabled\": true, \"phpVersions\": [$(json_list "$PHP")]$web_extra }")
    parts+=("  \"certbot\": { \"enabled\": true${EMAIL:+, \"email\": \"$EMAIL\"} }")
    parts+=("  \"pureFtpd\": { \"enabled\": true }")
  fi
  [ -n "$DB" ] && parts+=("  \"mariaDb\": { \"enabled\": true }")
  if [ -n "$DNS" ]; then
    parts+=("  \"powerDns\": { \"enabled\": true, \"apiUrl\": \"http://127.0.0.1:$PDNS_PORT\", \"apiKey\": \"$PDNS_KEY\", \"nameservers\": [$(json_list "$(echo "$NS" | sed -E 's/([^,.])(,|$)/\1.\2/g')")] }")
  fi
  [ -f "$f" ] && cp -p "$f" "$f.bak.$(date +%Y%m%d%H%M%S)"
  { echo "{"; local i; for i in "${!parts[@]}"; do
      if [ "$i" -lt $(( ${#parts[@]} - 1 )) ]; then echo "${parts[$i]},"; else echo "${parts[$i]}"; fi
    done; echo "}"; } > "$f.new"
  chmod 600 "$f.new" && mv "$f.new" "$f"
  echo "Wrote $f (roles: $ROLES)"
}

if [ -n "$ROLES" ]; then
  [ -n "$WEB" ] && setup_web
  [ -n "$DB" ] && setup_db
  [ -n "$DNS" ] && setup_dns
  write_providers
  [ -n "$DNS" ] && [ -z "$NS" ] && echo "Note: no --ns given; set powerDns.nameservers in $DATA/providers.json before creating zones."
fi

# ---------------------------------------------------------------- agent
CURL_OPTS="-fsSL"; [ -n "$INSECURE" ] && CURL_OPTS="$CURL_OPTS -k"
echo "Downloading agent ($RID)..."
curl $CURL_OPTS -o "$BIN.new" "$PANEL/downloads/openhost-agent-$RID"
chmod 0755 "$BIN.new" && mv "$BIN.new" "$BIN"

"$BIN" enroll --panel "$PANEL" --token "$TOKEN" --data-dir "$DATA" $INSECURE

cat > /etc/systemd/system/openhost-agent.service <<UNIT
[Unit]
Description=OpenHost agent
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
ExecStart=$BIN run --data-dir $DATA
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
UNIT

if [ -d /run/systemd/system ]; then
  systemctl daemon-reload
  systemctl enable openhost-agent
  # restart, not start: a re-install must pick up the new binary and providers.json.
  systemctl restart openhost-agent
  echo "OpenHost agent installed and running. Logs: journalctl -u openhost-agent -f"
else
  echo "systemd is not running here: start the agent with: $BIN run --data-dir $DATA"
fi
