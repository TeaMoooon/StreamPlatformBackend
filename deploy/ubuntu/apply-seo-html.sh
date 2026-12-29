#!/usr/bin/env bash
# Send SPA HTML, sitemap, and robots through the API renderer on this LAN host.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SNIPPET_SRC="$ROOT/frontend-cache.conf"
LIVE_NGINX="/etc/nginx/nginx.conf"
SNIPPET_DST="/etc/nginx/snippets/frontend-cache.conf"
BACKUP="/etc/nginx/nginx.conf.pre-seo-html-2026-12-27"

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

python3 - "$LIVE_NGINX" << 'PY'
from pathlib import Path
import sys

path = Path(sys.argv[1])
text = path.read_text()
if "        location / {\n            proxy_pass http://127.0.0.1:5156;\n" in text:
    print("Live nginx already sends pages straight to the API renderer")
    raise SystemExit(0)
if "location @spa_html" in text and "location = / {" in text and "proxy_pass http://127.0.0.1:5156/;" in text:
    print("Live nginx already proxies SPA HTML to the API renderer")
    raise SystemExit(0)

old = """        location / {
            root /var/www/SystemStream/build;

            try_files $uri $uri/ /index.html;

            index index.html;
            include /etc/nginx/snippets/security-headers.conf;
            add_header Cache-Control "no-cache" always;
        }
"""
new = """        location = / {
            proxy_pass http://127.0.0.1:5156/;
            proxy_http_version 1.1;
            proxy_set_header Host $host;
            proxy_set_header X-Real-IP $remote_addr;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
            proxy_set_header Connection "";
            include /etc/nginx/snippets/security-headers.conf;
            add_header Cache-Control "no-cache" always;
        }

        location / {
            root /var/www/SystemStream/build;

            try_files $uri $uri/ @spa_html;

            index index.html;
            include /etc/nginx/snippets/security-headers.conf;
            add_header Cache-Control "no-cache" always;
        }

        location @spa_html {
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
if old not in text:
    raise SystemExit("HTTPS SPA location pattern not found in live nginx.conf")
if text.count(old) != 1:
    raise SystemExit("Unexpected number of SPA location patterns; aborting")
path.write_text(text.replace(old, new, 1))
print("Patched live nginx.conf")
PY

install -m 644 "$SNIPPET_SRC" "$SNIPPET_DST"

nginx -t
systemctl reload nginx
echo "nginx reloaded with SPA HTML renderer"
