# reTerminal as an audio panel

The [Seeed reTerminal](https://wiki.seeedstudio.com/reTerminal/) (Raspberry Pi CM4, 5" 720×1280 DSI touch
screen, light sensor, four keys) runs the Linux audio board from [`linux/`](../linux/README.md): sound on
I2S or USB, the panel UI in Chromium full screen, landscape. This page is what it took on our unit, so a
second one (or a reinstall) goes quickly.

## Install

1. **Image:** Seeed's Raspberry Pi OS Bookworm 64-bit with the reTerminal drivers
   (`2024-03-14-Raspbian-reTerminal-arm64.zip`). Flash it with rpiboot (boot switch down, USB-C to the PC)
   and the Raspberry Pi Imager: pick the **device** (`RPi-MSD-0001`, ~32 GB), "Use custom", the `.img`.
   - Unpack the zip first: on our PC the Imager wrote the `.img` as a file onto the old boot partition
     instead of flashing it.
   - Answer **No** to OS customisation; Seeed warns it breaks the display drivers.
2. **Headless first boot** (the wizard needs a working screen): on the `bootfs` drive put an empty file
   `ssh` and `userconf.txt` with `user:<hash>` (`openssl passwd -6`).
3. **Power:** the original Raspberry Pi 5.1 V / 3 A supply. With a weaker one `vcgencmd get_throttled`
   reported under-voltage (`0x50005`).
4. **Updates:** hold the kernel first, then `apt full-upgrade` (a plain `upgrade` keeps the desktop
   packages back and leaves the session crashing):
   ```sh
   sudo apt-mark hold linux-image-rpi-v8 linux-image-rpi-2712 linux-headers-rpi-v8 linux-headers-rpi-2712 raspi-firmware
   sudo apt-get full-upgrade
   sudo raspi-config nonint do_wayland W3     # labwc, the current Raspberry Pi OS session
   ```
   Display, touch and accelerometer are Seeed DKMS modules built for kernel 6.6.20; a newer kernel may
   leave the screen black.
5. **Panel service:** `linux\deploy.ps1 -PanelHost <ip> -Setup` from Windows (SSH key login). The setup
   also installs everything below that is specific to this device.

## Quirks of our unit

| What | Seen | Fix |
| --- | --- | --- |
| `~/.config` owned by root in the image | the session could not read its settings: portrait, UK keyboard | `chown -R` the home folder |
| Screen is portrait | DSI panel is 720×1280 | kanshi `transform 270` ([kanshi-config](../linux/reterminal/kanshi-config)) |
| Touch off by 90° | the touch controller already reports landscape, the compositor rotates it again | libinput calibration `0 -1 1 1 0 0` ([udev rule](../linux/reterminal/99-reterminal-touch.rules)) |
| Lists did not scroll with a finger | labwc passed touch as a mouse | `mouseEmulation="no"` ([labwc-rc.xml](../linux/reterminal/labwc-rc.xml)) |
| Keys and LEDs missing (`gpio_keys` deferred) | the IO expander (MCP23008) sits at **0x20**; Seeed's overlay expects 0x38 | own overlay for the keys only ([reterminal-keys.dts](../linux/reterminal/reterminal-keys.dts)) |
| `addr=0x20` in Seeed's overlay turned the screen black | expander lines 4–7 (LEDs, buzzer) are tied to the display on this revision | never drive lines 4–7; LEDs and buzzer stay off |
| Buzzer | on/off only, and on those lines | not used |
| Wi-Fi country CN | set by the image | `raspi-config nonint do_wifi_country DE` |
| Wi-Fi slow in bursts (ping 2–360 ms) | NetworkManager power saving | `wifi.powersave = 2` for every connection |

The keys come as KEY_F13–F16 (F1, F2, F3, O = expander lines 0, 2, 1, 3, interrupt on GPIO 6), so they never
type into the page; the service reads them from the input device `reterminal_keys`.

Free for I2S: GPIO 18 (BCLK, pin 12), 19 (LRCLK, pin 35), 21 (DIN, pin 40). Seeed's overlay uses GPIO 6 and
13 and I2C3 on 4/5. MAX98357A: VIN on 5 V (pin 2), GND (pin 6), `dtoverlay=max98357a`.

## Light sensor and backlight

LTR-303 at `/sys/bus/iio/devices/iio:device0/in_illuminance_input`; backlight at
`/sys/class/backlight/1-0045` (0–255, writable for the `video` group after setup). With "Light sensor" on
(MORE page) the screen follows the room on a log scale: full at 300 lx, the "In the dark" share at 1 lx.

## Network

- Wired is best. On Wi-Fi (5 GHz, −73 dBm through a floor) the wall picture runs at ~27 fps after
  turning power saving off; sound breaks up at that signal. 2.4 GHz was no better on our unit (it dropped
  the link twice: "too many missed ACKs").
- A device that moves from cable to Wi-Fi gets a new address. verpixeld follows it now: it remembers each
  panel's name ("host" in /status); a panel gone for 15 s is looked for by that name in the subnet once a
  minute, and a panel that reports another address (back on LAN while Wi-Fi is still up) moves there if it
  answers with the same name. Before that, the reTerminal on Wi-Fi got no sound, pictures or play state at
  all (verpixeld kept sending to the LAN address), which made it look frozen.
- The service pins Wi-Fi to 2.4 GHz when 5 GHz is weak and 2.4 GHz of the same network clearly stronger
  (measured 30.11.: 5 GHz −76 dBm, 14 Mbit/s, ping 112 ms; 2.4 GHz −58 dBm, 72 Mbit/s, ping 7 ms).
- 2.4 GHz channel 6 is crowded here (8 networks, among them a printer's Wi-Fi Direct at 65 %), and all three
  of the router's networks sit on it; channels 1 and 11 were empty. The ESP32 speaker (2.4 GHz only) loses
  packets in bursts there. Moving the router's 2.4 GHz to channel 1 or 11 is the next thing to try.
- 01.12.: with channel 6 excluded, two access points of the network (94:2A:6F:7C:23:56 and
  1C:0B:8B:54:CD:DB) both sat on channel 1. The reTerminal then lost 45 % of its pings to the router over
  Wi-Fi and dropped the link with reason 34 (too many unacknowledged frames: a disturbed channel). Give each
  access point its own fixed 2.4 GHz channel (1 and 11).
- The antenna: Seeed's image sets `dtparam=ant2` (the external antenna in the case on the CM4's U.FL
  socket). The onboard antenna was weaker in a test (−75 instead of −68 dBm), so `ant2` stays.
- Bluetooth shares the radio with 2.4 GHz Wi-Fi; switching it off helped a little. It is not needed here.
- A weak Wi-Fi link hurts the others on the same access point even when nothing uses it: the reTerminal
  (best access point 52 %, the next 37 % at −79 dBm) kept retrying at low rates. With its radio off, the
  ESP32 speaker on the same access point went from over 1000 lost packets a minute to 120 in 3 minutes. The
  service now switches Wi-Fi off while the LAN cable is in and on again without it (unless it was switched
  off on the MORE page). At this spot the reTerminal belongs on the cable.
