#!/usr/bin/env bash
# Serve only listed frontend files from disk and send every other page,
# including channels with a dot such as /dr.dre, to the API renderer.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SNIPPET_SRC="$ROOT/frontend-cache.conf"
LIVE_NGINX="/etc/nginx/nginx.conf"
SNIPPET_DST="/etc/nginx/snippets/frontend-cache.conf"
BACKUP="/etc/nginx/nginx.conf.pre-channel-routes-2026-12-29"
SNIPPET_BACKUP="/etc/nginx/snippets/frontend-cache.conf.pre-channel-routes-2026-12-29"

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
if [[ -f "$SNIPPET_DST" && ! -f "$SNIPPET_BACKUP" ]]; then
  cp -a "$SNIPPET_DST" "$SNIPPET_BACKUP"
  echo "Backup: $SNIPPET_BACKUP"
fi

python3 - "$LIVE_NGINX" << 'PY'
from pathlib import Path
import re
import sys

path = Path(sys.argv[1])
text = path.read_text()
new = """        location / {
            proxy_pass http://127.0.0.1:5156;
            proxy_http_version 1.1;
            proxy_set_header Host $host;
            proxy_set_header X-Real-IP $remote_addr;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
            proxy_set_header Connection "";
            include /etc/nginx/snippets/security-headers.conf;
            add_header Cache-Control "no-cache" always;
        }
"""
if new in text and "location @spa_html" not in text:
    print("Live nginx already sends pages straight to the API renderer")
    raise SystemExit(0)

pattern = re.compile(
    r"        location = / \{\n            proxy_pass http://127\.0\.0\.1:5156/;\n"
    r".*?        location @spa_html \{\n.*?\n        \}\n",
    re.S,
)
matches = pattern.findall(text)
if len(matches) != 1 or "try_files $uri $uri/ @spa_html;" not in matches[0]:
    raise SystemExit("Expected one SPA HTML block from apply-seo-html.sh in live nginx.conf")
path.write_text(pattern.sub(lambda _: new, text, count=1))
print("Patched live nginx.conf")
PY

install -m 644 "$SNIPPET_SRC" "$SNIPPET_DST"

if ! nginx -t; then
  cp -a "$BACKUP" "$LIVE_NGINX"
  if [[ -f "$SNIPPET_BACKUP" ]]; then
    cp -a "$SNIPPET_BACKUP" "$SNIPPET_DST"
  fi
  echo "nginx test failed; restored the previous config" >&2
  exit 1
fi
systemctl reload nginx
echo "nginx reloaded with channel routes"
