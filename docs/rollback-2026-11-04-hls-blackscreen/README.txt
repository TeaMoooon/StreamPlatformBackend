Rollback: 2026-11-04 HLS black screen / endless loading

What was changed
----------------
1) /usr/local/bin/hls_transcoder.sh  (live path used by nginx exec_push)
   + repo copies:
     StreamPlatformBackend/scripts/hls_transcoder.sh
     StreamPlatformBackend/deploy/ubuntu/hls_transcoder.sh
   Diff intent:
     -bf 0 / x264 bframes=0
     audio via aresample=async + asplit (was raw -map 0:a?)
     -max_interleave_delta 0

2) SystemStream/src/components/videoPlayer/VideoPlayer.tsx
   Live pause no longer calls hls.stopLoad() (that froze loading when autoplay
   failed or the tab paused briefly).

3) Frontend production build under SystemStream/build/ (after npm run build)

How to roll back transcoder (immediate)
---------------------------------------
  sudo cp docs/rollback-2026-11-04-hls-blackscreen/hls_transcoder.sh.usr-local-bin \
    /usr/local/bin/hls_transcoder.sh
  sudo chmod 755 /usr/local/bin/hls_transcoder.sh
  # restart ffmpeg for the live key, e.g.:
  sudo pkill -9 -f 'ffmpeg.*live_2_'
  # OBS reconnect, or:
  sudo -u www-data /usr/local/bin/hls_transcoder.sh live_2_3ee3cae94dec48c88e4b1620b8f8f7e0 &

How to roll back player source
------------------------------
  cp docs/rollback-2026-11-04-hls-blackscreen/VideoPlayer.tsx \
    SystemStream/src/components/videoPlayer/VideoPlayer.tsx
  # then rebuild SPA

How to roll back built SPA without rebuild
------------------------------------------
  cp docs/rollback-2026-11-04-hls-blackscreen/748.31c2beca.chunk.js SystemStream/build/static/js/
  cp docs/rollback-2026-11-04-hls-blackscreen/468.d9e23392.chunk.js SystemStream/build/static/js/
  cp docs/rollback-2026-11-04-hls-blackscreen/asset-manifest.json SystemStream/build/
  cp docs/rollback-2026-11-04-hls-blackscreen/index.html SystemStream/build/
  # Note: only valid if build hashes still match these filenames.

Apply permanent transcoder install (needs your sudo password)
-----------------------------------------------------------
  sudo cp /var/www/StreamPlatformBackend/scripts/hls_transcoder.sh /usr/local/bin/hls_transcoder.sh
  sudo chmod 755 /usr/local/bin/hls_transcoder.sh

Until that is done, the live ffmpeg was started manually from the repo script.
An OBS reconnect will run the OLD /usr/local/bin script again.

Current live session after fix (2026-11-04 ~14:16 UTC)
------------------------------------------------------
  ffmpeg started from scripts/hls_transcoder.sh (bf=0, aresample)
  Frontend rebuilt under SystemStream/build/

Repo transcoder reverted 2026-11-05T13:41:15+00:00: scripts+deploy restored from this folder; player fix KEPT.
