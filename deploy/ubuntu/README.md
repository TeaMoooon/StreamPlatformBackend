# Справка: конфиги Ubuntu-сервера

Копии «как сейчас на машине». Обновляйте вручную после правок на сервере.

| Файл в репо | Путь на сервере |
|-------------|-----------------|
| `nginx.conf` | `/etc/nginx/nginx.conf` |
| `security-headers.conf` | `/etc/nginx/snippets/security-headers.conf` |
| `staff-frontend.conf` | `/etc/nginx/snippets/staff-frontend.conf` |
| `frontend-cache.conf` | `/etc/nginx/snippets/frontend-cache.conf` |
| `streamplatform-backend.service` | `/etc/systemd/system/streamplatform-backend.service` |
| `mediamtx.yml` | `/etc/mediamtx/mediamtx.yml` |
| `mediamtx.service` | `/etc/systemd/system/mediamtx.service` |
| `streamplatform-mediamtx-unpublish` | `/usr/local/bin/streamplatform-mediamtx-unpublish` |
| `tools/hls-ladder` | `/usr/local/bin/streamplatform-hls-ladder` (копия каждой видеодорожки в плейлист зрителя) |
| `hls_transcoder.sh` | `/usr/local/bin/hls_transcoder.sh` (не вызывается) |

## Секреты (appsettings.Local.json)

Секреты **только** в gitignored `StreamPlatformBackend/appsettings.Local.json` на диске
(`chmod 600`, владелец сервиса). Шаблон: `appsettings.Local.json.example`.

```bash
# создать/усилить Local + права 600
bash /var/www/StreamPlatformBackend/deploy/ubuntu/harden-local-secrets.sh

# синхронизировать Rtmp:Secret в nginx snippet (sudo)
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/sync-rtmp-secret-from-local.sh

systemctl restart streamplatform-backend
```

Альтернатива: `deploy/ubuntu/backend.env` + systemd `EnvironmentFile=` (тоже gitignored).

## RTMP callback secret

Секрет **не** передаётся в query string (`?secret=`). MediaMTX бьёт в
`http://127.0.0.1:5155/mediamtx/auth` — локальный HTTP-прокси добавляет
`X-Rtmp-Secret` из `/etc/nginx/snippets/rtmp-callback-secret.conf`
(= `Rtmp:Secret` в Local). Личность стрима — ключ в пути `live/live_{userId}_{guid}`,
не user/password. Пустые user/password для RTMP нормальны.

Применить nginx-шаблон:

```bash
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-rtmp-callback-auth.sh
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/sync-rtmp-secret-from-local.sh
```

Query `?secret=` больше не принимается API — только заголовок `X-Rtmp-Secret` через прокси `:5155`.

Сброс живого publisher при бане или смене ключа — `POST` Control API MediaMTX
(`Rtmp:MediaMtxApiUrl`, по умолчанию `http://127.0.0.1:9997`): список RTMP-соединений
и kick того, чей путь `live/{streamKey}`.

Установка бинарника 1.22.1 и юнита (порт 1935 к этому моменту должен быть свободен):

```bash
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/install-mediamtx.sh
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-rtmp-control.sh
sudo systemctl enable --now mediamtx
sudo systemctl restart mediamtx
```

После обновления шаблона nginx:

```bash
sudo cp /var/www/StreamPlatformBackend/deploy/ubuntu/security-headers.conf /etc/nginx/snippets/security-headers.conf
sudo cp /var/www/StreamPlatformBackend/deploy/ubuntu/staff-frontend.conf /etc/nginx/snippets/staff-frontend.conf
sudo cp /var/www/StreamPlatformBackend/deploy/ubuntu/frontend-cache.conf /etc/nginx/snippets/frontend-cache.conf
sudo cp /var/www/StreamPlatformBackend/deploy/ubuntu/nginx.conf /etc/nginx/nginx.conf
sudo nginx -t && sudo systemctl reload nginx
```

CSP in that snippet is `Content-Security-Policy-Report-Only`. It does not block the player. Do not copy the public `nginx.conf` onto this LAN VM.

On this LAN VM:

```bash
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-security-headers.sh
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-staff-frontend.sh
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-seo-html.sh
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/apply-channel-routes.sh
```

`frontend-cache.conf` отдаёт с диска только перечисленные папки и корневые файлы сборки. Новый корневой файл или папку в `SystemStream/public` нужно добавить в этот сниппет. Список расширений файлов совпадает с `NicknameRules.FileExtensions` и `SystemStream/src/validation/nicknameRules.ts`.

## Логи nginx

В `nginx.conf` уровень `error_log` — **warn** (не `debug`: debug раздувает `error.log` до гигабайт на live HLS).

Применить на сервере и освободить место (~7 ГБ):

```bash
sudo bash /var/www/StreamPlatformBackend/deploy/ubuntu/fix-nginx-logs.sh
```

Скрипт: копирует конфиг в `/etc/nginx/` и `CopySysFiles/`, очищает `error.log`, reload nginx, при необходимости `logrotate rotate 7`.
