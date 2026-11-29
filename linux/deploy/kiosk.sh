#!/bin/sh
# Chromium full screen on the panel page, started (and restarted) by labwc via lwrespawn.
# Waits until the service answers, so the page does not open on an error.
URL="http://localhost:5000/"
for i in $(seq 1 60); do
  curl -s -m 1 -o /dev/null "$URL/status" && break
  sleep 1
done
exec chromium --kiosk --app="$URL" --incognito --noerrdialogs --disable-infobars --no-first-run \
  --disable-session-crashed-bubble --disable-features=Translate,TouchpadOverscrollHistoryNavigation \
  --overscroll-history-navigation=0 --disable-pinch --check-for-update-interval=31536000 \
  --password-store=basic --ozone-platform=wayland --autoplay-policy=no-user-gesture-required
