#!/usr/bin/env bash
# Builds a self-contained OpenHost panel package (no .NET runtime or Docker needed on the target):
#   openhost-panel-<rid>.tar.gz = panel/ (binary + UI) + agents/ (agent binaries served to managed servers)
# Usage: deploy/build-panel.sh [linux-x64|linux-arm64]   (needs the .NET 10 SDK and Node 22)
# Version: $OPENHOST_VERSION, else the git tag openhost-vX.Y.Z on HEAD, else <Directory.Build.props version>-dev.<UTC time>.
# Panel and agents share it; the panel offers "update agent" to servers running an older one.
set -euo pipefail
RID="${1:-linux-x64}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="${OPENHOST_VERSION:-}"
if [ -z "$VERSION" ]; then
  tag="$(git -C "$ROOT" describe --tags --exact-match --match 'openhost-v*' 2>/dev/null || true)"
  if [ -n "$tag" ]; then VERSION="${tag#openhost-v}"
  else VERSION="$(grep -oP '(?<=<Version>)[^<]+' "$ROOT/Directory.Build.props")-dev.$(date -u +%Y%m%d%H%M)"; fi
fi
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo "Bad version '$VERSION'" >&2; exit 2; }
echo "== Version $VERSION"
OUT="$ROOT/artifacts/openhost-panel-$RID"
rm -rf "$OUT" && mkdir -p "$OUT/panel" "$OUT/agents"

echo "== UI"
(cd "$ROOT/web" && npm ci --no-audit --no-fund && npm run build)

echo "== Panel ($RID)"
dotnet publish "$ROOT/src/OpenHost.Panel" -c Release -r "$RID" --self-contained true -p:Version="$VERSION" -o "$OUT/panel"

echo "== Agents"
for a in linux-x64 linux-arm64 win-x64; do
  tmp="$(mktemp -d)"
  dotnet publish "$ROOT/src/OpenHost.Agent" -c Release -r "$a" -p:EnableCompressionInSingleFile=true -p:Version="$VERSION" -o "$tmp"
  if [ "$a" = win-x64 ]; then cp "$tmp/openhost-agent.exe" "$OUT/agents/openhost-agent-$a.exe"
  else cp "$tmp/openhost-agent" "$OUT/agents/openhost-agent-$a"; fi
  rm -rf "$tmp"
done

cp "$ROOT/deploy/install-panel.sh" "$OUT/"
echo "$VERSION" > "$OUT/VERSION"
echo "$VERSION" > "$OUT/agents/VERSION"   # served next to the binaries; the panel offers it to older agents
tar -C "$ROOT/artifacts" -czf "$ROOT/artifacts/openhost-panel-$RID.tar.gz" "openhost-panel-$RID"
echo "Package: $ROOT/artifacts/openhost-panel-$RID.tar.gz"
