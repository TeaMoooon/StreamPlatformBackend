#!/usr/bin/env bash
# Cache headers, sitemap, and 404 for missing frontend files on this LAN host.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SNIPPET_SRC="$ROOT/frontend-cache.conf"
LIVE_NGINX="/etc/nginx/nginx.conf"
SNIPPET_DST="/etc/nginx/snippets/frontend-cache.conf"
BACKUP="/etc/nginx/nginx.conf.pre-frontend-cache-2026-12-27"

if [[ "$(id -u)" -ne 0 ]]; then
  echo "Run as root: sudo bash $0" >&2
  exit 1
fi

if [[ ! -f "$SNIPPET_SRC" ]]; then
  echo "Missing $SNIPPET_SRC" >&2
  exit 1
fi

if grep -q "server_name strimeno.ru;" "$LIVE_NGINX"; then
  echo "This script patches the LAN nginx.conf. On the public host, install the snippet and the public template separately." >&2
  exit 1
fi

if [[ ! -f "$BACKUP" ]]; then
  cp -a "$LIVE_NGINX" "$BACKUP"
  echo "Backup: $BACKUP"
fi

install -m 644 "$SNIPPET_SRC" "$SNIPPET_DST"

python3 - "$LIVE_NGINX" << 'PY'
from pathlib import Path
import sys

path = Path(sys.argv[1])
text = path.read_text()
include = "include /etc/nginx/snippets/frontend-cache.conf;"
if include in text:
    print("Live nginx already includes frontend-cache.conf")
    raise SystemExit(0)

old = """        include /etc/nginx/snippets/staff-frontend.conf;

        location / {
            root /var/www/SystemStream/build;

            try_files $uri $uri/ /index.html;

            index index.html;
        }
"""
new = """        include /etc/nginx/snippets/staff-frontend.conf;
        include /etc/nginx/snippets/frontend-cache.conf;

        location / {
            root /var/www/SystemStream/build;

            try_files $uri $uri/ /index.html;

            index index.html;
            include /etc/nginx/snippets/security-headers.conf;
            add_header Cache-Control "no-cache" always;
        }
"""
if old not in text:
    raise SystemExit("HTTPS SPA location pattern not found in live nginx.conf")
if text.count(old) != 1:
    raise SystemExit("Unexpected number of SPA location patterns; aborting")
path.write_text(text.replace(old, new, 1))
print("Patched live nginx.conf")
PY

nginx -t
systemctl reload nginx
echo "nginx reloaded with frontend cache and file 404s"
