#!/bin/bash
# Install MediaMTX 1.22.1 (URL parsing for OBS multitrack is fixed since 1.20.0).
# Does not reload nginx and does not start the service: port 1935 must be free first.
set -euo pipefail

VER=1.22.1
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
ARCH="$(uname -m)"
case "$ARCH" in
  x86_64) PKG_ARCH=amd64 ;;
  aarch64|arm64) PKG_ARCH=arm64 ;;
  *) echo "unsupported arch: $ARCH" >&2; exit 1 ;;
esac

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

install_hls_ladder() {
  local root="$1"
  local tmp="$2"
  local pkg_arch="$3"
  local go_ver="1.27.5"
  local go_bin="/usr/local/go/bin/go"
  if [[ ! -x "$go_bin" ]]; then
    curl -fsSL -o "$tmp/go.tgz" "https://go.dev/dl/go${go_ver}.linux-${pkg_arch}.tar.gz"
    rm -rf /usr/local/go
    tar -C /usr/local -xzf "$tmp/go.tgz"
  fi
  (
    cd "$root/tools/hls-ladder"
    GOPROXY="https://proxy.golang.org,direct" "$go_bin" test ./...
    GOPROXY="https://proxy.golang.org,direct" "$go_bin" build -o "$tmp/streamplatform-hls-ladder" .
  )
  install -m 0755 "$tmp/streamplatform-hls-ladder" /usr/local/bin/streamplatform-hls-ladder
}

URL="https://github.com/bluenviron/mediamtx/releases/download/v${VER}/mediamtx_v${VER}_linux_${PKG_ARCH}.tar.gz"
curl -fsSL -o "$TMP/mediamtx.tar.gz" "$URL"
tar -xzf "$TMP/mediamtx.tar.gz" -C "$TMP"

install -m 0755 "$TMP/mediamtx" /usr/local/bin/mediamtx
install -d -m 0755 /etc/mediamtx
install -m 0644 "$ROOT/deploy/ubuntu/mediamtx.yml" /etc/mediamtx/mediamtx.yml
install -m 0755 "$ROOT/deploy/ubuntu/streamplatform-mediamtx-unpublish" /usr/local/bin/streamplatform-mediamtx-unpublish
install -m 0644 "$ROOT/deploy/ubuntu/mediamtx.service" /etc/systemd/system/mediamtx.service
install_hls_ladder "$ROOT" "$TMP" "$PKG_ARCH"
systemctl daemon-reload

echo "installed mediamtx ${VER} and streamplatform-hls-ladder. Then: systemctl restart mediamtx"
