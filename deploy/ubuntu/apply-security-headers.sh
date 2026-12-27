#!/usr/bin/env bash
# Install report-only browser security headers on this host.
# Patches the live LAN nginx.conf in place. Does not copy the public template
# onto a machine that has no strimeno.ru vhost.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SNIPPET_SRC="$ROOT/security-headers.conf"
LIVE_NGINX="/etc/nginx/nginx.conf"
SNIPPET_DST="/etc/nginx/snippets/security-headers.conf"
BACKUP="/etc/nginx/nginx.conf.pre-security-headers-2026-12-27"
COPY_DIR="/var/www/CopySysFiles"

if [[ "$(id -u)" -ne 0 ]]; then
  echo "Run as root: sudo bash $0" >&2
  exit 1
fi

if [[ ! -f "$SNIPPET_SRC" ]]; then
  echo "Missing $SNIPPET_SRC" >&2
  exit 1
fi

if [[ ! -f "$BACKUP" ]]; then
  cp -a "$LIVE_NGINX" "$BACKUP"
  echo "Backup: $BACKUP"
else
  echo "Backup already exists: $BACKUP"
fi

install -m 644 "$SNIPPET_SRC" "$SNIPPET_DST"

python3 - "$LIVE_NGINX" << 'PY'
from pathlib import Path
import sys

path = Path(sys.argv[1])
text = path.read_text()
include = "include /etc/nginx/snippets/security-headers.conf;"

if include in text:
    print("Live nginx already includes security-headers.conf")
    raise SystemExit(0)

old_server = """        ssl_session_cache shared:SSL:10m;
        ssl_session_timeout 10m;

        #
        # REACT
        #
"""
new_server = """        ssl_session_cache shared:SSL:10m;
        ssl_session_timeout 10m;

        include /etc/nginx/snippets/security-headers.conf;

        #
        # REACT
        #
"""
old_hls = """            add_header Cache-Control no-cache;
            add_header Access-Control-Allow-Origin $hls_cors_origin always;
            add_header Access-Control-Allow-Methods "GET, OPTIONS" always;
            add_header Vary Origin always;

            expires -1;
"""
new_hls = """            add_header Cache-Control no-cache;
            add_header Access-Control-Allow-Origin $hls_cors_origin always;
            add_header Access-Control-Allow-Methods "GET, OPTIONS" always;
            add_header Vary Origin always;
            include /etc/nginx/snippets/security-headers.conf;

            expires -1;
"""

if "server_name strimeno.ru;" in text:
    raise SystemExit("This script patches the LAN nginx.conf. On the public host, install the snippet and the public template separately.")

if old_server not in text:
    raise SystemExit("HTTPS server block pattern not found in live nginx.conf")
if old_hls not in text:
    raise SystemExit("HLS add_header pattern not found in live nginx.conf")
if text.count(old_server) != 1 or text.count(old_hls) != 1:
    raise SystemExit("Unexpected number of nginx patterns; aborting")

path.write_text(text.replace(old_server, new_server, 1).replace(old_hls, new_hls, 1))
print("Patched live nginx.conf")
PY

if [[ -d "$COPY_DIR" ]]; then
  cp -a "$COPY_DIR/copy_nginx.conf" "$COPY_DIR/copy_nginx.conf.pre-security-headers-2026-12-27" 2>/dev/null || true
  install -m 644 "$SNIPPET_SRC" "$COPY_DIR/copy_security-headers.conf"
  install -m 644 "$LIVE_NGINX" "$COPY_DIR/copy_nginx.conf"
fi

nginx -t
systemctl reload nginx
echo "nginx reloaded with report-only security headers"
