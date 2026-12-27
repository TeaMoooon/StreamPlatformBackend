#!/usr/bin/env bash
# Gate /staff and /staff-assets behind GET /api/staff/me on this host.
# Patches the live LAN nginx.conf in place. Does not copy the public template
# onto a machine that has no strimeno.ru vhost.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SNIPPET_SRC="$ROOT/staff-frontend.conf"
LIVE_NGINX="/etc/nginx/nginx.conf"
SNIPPET_DST="/etc/nginx/snippets/staff-frontend.conf"
BACKUP="/etc/nginx/nginx.conf.pre-staff-frontend-2026-12-27"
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

python3 - <<'PY'
from pathlib import Path

live = Path("/etc/nginx/nginx.conf")
text = live.read_text()
include = "        include /etc/nginx/snippets/staff-frontend.conf;\n"
needle = "        location / {\n            root /var/www/SystemStream/build;"

if include in text:
    print("Live nginx already includes staff-frontend.conf")
elif needle not in text:
    raise SystemExit("Could not find the React location / block in live nginx.conf")
else:
    live.write_text(text.replace(needle, include + "\n" + needle, 1))
    print("Patched live nginx.conf")
PY

nginx -t
systemctl reload nginx

if [[ -d "$COPY_DIR" ]]; then
  install -m 644 "$SNIPPET_SRC" "$COPY_DIR/copy_staff-frontend.conf"
  python3 - <<'PY'
from pathlib import Path

copy = Path("/var/www/CopySysFiles/copy_nginx.conf")
if not copy.exists():
    raise SystemExit(0)
text = copy.read_text()
include = "        include /etc/nginx/snippets/staff-frontend.conf;\n"
needle = "        location / {\n            root /var/www/SystemStream/build;"
if include not in text and needle in text:
    copy.write_text(text.replace(needle, include + "\n" + needle, 1))
    print("Patched CopySysFiles/copy_nginx.conf")
else:
    print("CopySysFiles nginx copy already includes staff-frontend.conf or uses another layout")
PY
fi

echo "nginx reloaded with staff frontend gate"
