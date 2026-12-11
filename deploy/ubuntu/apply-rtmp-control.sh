#!/bin/bash
# Applies the nginx template. RTMP ingest is MediaMTX, not nginx-rtmp.
# Publisher kick is the MediaMTX Control API (Rtmp:MediaMtxApiUrl), not /control.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
NGINX_CONF="$SCRIPT_DIR/nginx.conf"

if [[ "$(id -u)" -ne 0 ]]; then
  echo "Запусти с sudo: sudo bash $0"
  exit 1
fi

if ! grep -q 'location = /mediamtx/auth' "$NGINX_CONF"; then
  echo "В шаблоне нет /mediamtx/auth — проверь $NGINX_CONF"
  exit 1
fi

echo "==> Копируем nginx.conf"
cp "$NGINX_CONF" /etc/nginx/nginx.conf
if [[ -d /var/www/CopySysFiles ]]; then
  cp "$NGINX_CONF" /var/www/CopySysFiles/copy_nginx.conf || true
fi

# ngx_rtmp_module without an rtmp{} block segfaults workers and the site stops answering.
if [[ -e /etc/nginx/modules-enabled/50-mod-rtmp.conf ]]; then
  echo "==> отключаем ngx_rtmp_module"
  rm -f /etc/nginx/modules-enabled/50-mod-rtmp.conf
fi

echo "==> nginx -t"
nginx -t

echo "==> restart nginx"
systemctl restart nginx

echo "Готово. Порт 1935 должен слушать mediamtx, не nginx."
