#!/bin/sh
# One-time setup on the panel (run with sudo by deploy.ps1 -Setup). Safe to run again.
#   - systemd service verpixeld-audio (as the login user, restarts on failure, watchdog by systemd)
#   - backlight writable for the video group
#   - journal in RAM only (no wear on the eMMC)
#   - kiosk: labwc starts kanshi (screen rotation) and Chromium full screen on the panel page
set -e
USER_NAME="${1:-panel}"
HOME_DIR=$(getent passwd "$USER_NAME" | cut -d: -f6)
APP="$HOME_DIR/verpixeld-audio"

cat > /etc/systemd/system/verpixeld-audio.service <<EOF
[Unit]
Description=verpixeld audio board (PixTone receiver and panel page)
After=network-online.target sound.target
Wants=network-online.target

[Service]
User=$USER_NAME
Group=$USER_NAME
SupplementaryGroups=audio video input
WorkingDirectory=$APP
Environment=VPA_SETTINGS=$HOME_DIR/.config/verpixeld-audio/settings.json
Environment=DOTNET_gcServer=0
Environment=DOTNET_GCHeapHardLimit=0x10000000
ExecStart=$APP/verpixeld-audio
Restart=always
RestartSec=2
Nice=-5
IOSchedulingClass=realtime

[Install]
WantedBy=multi-user.target
EOF

mkdir -p "$HOME_DIR/.config/verpixeld-audio"
chown "$USER_NAME:$USER_NAME" "$HOME_DIR/.config/verpixeld-audio"

cat > /etc/udev/rules.d/99-verpixeld-backlight.rules <<'EOF'
SUBSYSTEM=="backlight", RUN+="/bin/chgrp video /sys%p/brightness", RUN+="/bin/chmod g+w /sys%p/brightness"
EOF
udevadm control --reload
udevadm trigger --subsystem-match=backlight --action=add

mkdir -p /etc/systemd/journald.conf.d
cat > /etc/systemd/journald.conf.d/verpixeld-volatile.conf <<'EOF'
[Journal]
Storage=volatile
RuntimeMaxUse=32M
EOF
systemctl restart systemd-journald

# Kiosk: the user's labwc autostart replaces the desktop (file manager, taskbar).
LABWC="$HOME_DIR/.config/labwc"
mkdir -p "$LABWC"
if [ -f "$LABWC/autostart" ] && ! grep -q verpixeld "$LABWC/autostart"; then
  cp "$LABWC/autostart" "$LABWC/autostart.before-kiosk"
fi
cat > "$LABWC/autostart" <<EOF
# verpixeld audio panel kiosk (setup.sh). The desktop is in autostart.before-kiosk or /etc/xdg/labwc/autostart.
/usr/bin/kanshi &
/usr/bin/lwrespawn $APP/kiosk.sh &
EOF
# Real touch events for the page (finger scrolling); with mouse emulation Chromium only sees clicks.
if [ -f "$LABWC/rc.xml" ]; then
  sed -i 's/mouseEmulation="yes"/mouseEmulation="no"/' "$LABWC/rc.xml"
fi
chown -R "$USER_NAME:$USER_NAME" "$LABWC"

# Wi-Fi from the panel page: the service user may scan and connect through NetworkManager.
mkdir -p /etc/polkit-1/rules.d
rm -f /etc/polkit-1/rules.d/50-verpixeld-network.rules  # 1.0 name; 40 decides before the pkla rules (49)
cat > /etc/polkit-1/rules.d/40-verpixeld-network.rules <<EOF
// verpixeld audio panel (setup.sh): Wi-Fi menu on the panel page
polkit.addRule(function(action, subject) {
  if (action.id.indexOf("org.freedesktop.NetworkManager.") == 0 && subject.user == "$USER_NAME")
    return polkit.Result.YES;
});
EOF
# Wi-Fi power saving lets the chip sleep between beacons: packets then arrive in bursts with up to 400 ms
# delay, too slow for the wall picture. Off for every Wi-Fi connection.
mkdir -p /etc/NetworkManager/conf.d
printf '[connection]\nwifi.powersave = 2\n' > /etc/NetworkManager/conf.d/verpixeld-wifi-powersave.conf
for c in $(nmcli -t -f NAME,TYPE con show | grep wireless | cut -d: -f1); do
  nmcli con modify "$c" 802-11-wireless.powersave 2 || true
done

# The Seeed image sets the Wi-Fi country to CN; channels and power follow it.
if command -v raspi-config >/dev/null; then raspi-config nonint do_wifi_country DE || true; fi

# reTerminal (Seeed's overlay in config.txt): rotation, touch and the four keys, see docs/reterminal.md.
CFG=/boot/firmware/config.txt
RT="$APP/reterminal"
if grep -q "^dtoverlay=reTerminal" "$CFG" 2>/dev/null && [ -d "$RT" ]; then
  install -m 644 "$RT/99-reterminal-touch.rules" /etc/udev/rules.d/99-reterminal-touch.rules
  udevadm control --reload
  mkdir -p "$HOME_DIR/.config/kanshi"
  cp "$RT/kanshi-config" "$HOME_DIR/.config/kanshi/config"
  cp "$RT/labwc-rc.xml" "$LABWC/rc.xml"
  # The image ships ~/.config owned by root; the session could not read its own settings.
  chown -R "$USER_NAME:$USER_NAME" "$HOME_DIR/.config"
  if command -v dtc >/dev/null; then
    dtc -@ -q -I dts -O dtb -o /boot/firmware/overlays/reterminal-keys.dtbo "$RT/reterminal-keys.dts"
    if ! grep -q "^dtoverlay=reterminal-keys" "$CFG"; then
      printf '\n# The four keys only (expander at 0x20), docs/reterminal.md in verpixeld-audio\ndtoverlay=reterminal-keys\n' >> "$CFG"
      echo "keys overlay added: reboot once"
    fi
  fi
fi

systemctl daemon-reload
systemctl enable verpixeld-audio.service
echo "setup done"
