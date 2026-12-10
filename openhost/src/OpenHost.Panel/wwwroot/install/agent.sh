#!/usr/bin/env bash
# Installs the OpenHost agent on a Linux server and enrolls it with the panel.
# Usage: curl -fsSL https://PANEL/install/agent.sh | sudo bash -s -- --panel https://PANEL --token TOKEN [--insecure]
set -euo pipefail

PANEL="" TOKEN="" INSECURE=""
while [ $# -gt 0 ]; do
  case "$1" in
    --panel) PANEL="$2"; shift 2 ;;
    --token) TOKEN="$2"; shift 2 ;;
    --insecure) INSECURE="--insecure"; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
[ -n "$PANEL" ] && [ -n "$TOKEN" ] || { echo "--panel and --token are required" >&2; exit 2; }
[ "$(id -u)" -eq 0 ] || { echo "Run as root (sudo)." >&2; exit 1; }

case "$(uname -m)" in
  x86_64) RID="linux-x64" ;;
  aarch64|arm64) RID="linux-arm64" ;;
  *) echo "Unsupported architecture $(uname -m)" >&2; exit 1 ;;
esac

CURL_OPTS="-fsSL"; [ -n "$INSECURE" ] && CURL_OPTS="$CURL_OPTS -k"
BIN=/usr/local/bin/openhost-agent
DATA=/var/lib/openhost-agent

echo "Downloading agent ($RID)..."
curl $CURL_OPTS -o "$BIN.new" "$PANEL/downloads/openhost-agent-$RID"
chmod 0755 "$BIN.new" && mv "$BIN.new" "$BIN"

install -d -m 0700 "$DATA"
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

systemctl daemon-reload
systemctl enable --now openhost-agent
echo "OpenHost agent installed and running. Logs: journalctl -u openhost-agent -f"
