# verpixeld audio board for Linux

The verpixeld audio board as a .NET service, for a reTerminal (CM4) or any Raspberry Pi. To verpixeld it
looks like the RP2350 boards:

- `GET /status` on TCP 5000 (`kind` = `verpixeld-audio`, `board` = `linux`, `jpg` = 1)
- sound and panel data on UDP 7779, the wall picture on UDP 7780 (`pic` in `/status`)
- the wall picture as JPEG in the wall's real size (`VJPG`), not the 480-wide RGB565 of the small boards
- list names up to 95 bytes (`VLSX`) next to the 27-byte ones
- `VALV` once a second to where the last `VPLY` came from, so verpixeld shows the panel online even while
  `/status` answers slowly over Wi-Fi
- panel buttons go back as `VKEY` to where the last `VPLY` came from; with the wall visualizer on it sends
  `VSPC` (28 bands from what it plays)

## Sound

ALSA through `libasound`: any card, e.g. a MAX98357A on I2S (`dtoverlay=max98357a`) or a USB DAC; the
output is chosen on the panel (MORE). When ALSA's `default` names a card that is not there, the first real
card plays; `out` in `/status` shows which. Packets go into a queue; a thread writes them to the device:

- 30 ms are queued before playing starts (more on a jittery link: every underrun adds 30 ms, up to 300; a quiet minute takes 10 off). An empty queue is normal for a moment (the next packet is on its
  way): the writer waits while the device still has sound. Only a device about to run dry counts as an
  underrun, and then the cushion is built up again.
- Host and device clocks drift: queue plus device delay is held at the cushion plus about 35 ms by dropping or repeating one
  frame per packet when it is more than 15 ms off. `lat` in `/status` is the delay it aims for.
- Between streams it writes silence for 8 s (no amplifier pop), then closes the device.
- `/status` shows `fill`, `underrun`, `overrun`, `jumps` (index jumps), `maxGap` (longest gap between packets
  in the last 5 s) and `senders` for diagnosis.

## Panel page

`wwwroot/`, shown by Chromium in kiosk mode, 1280×720 landscape. The bigger pages use verpixeld's API
through the panel service (`/vp/*`, forwarded to the address verpixeld sends as `VAPI` or the one set on MORE):

- **PLAY**: cover (full size from verpixeld over the protocol's 80x80), title, progress, transport, volume, the
  film's audio track, what the queue plays next. Volume, mute and the volume keys set verpixeld's volume
  (it reaches every panel that plays the sound); Next plays the queue's next song while it holds songs.
- **FAVS**: verpixeld's favorites.
- **RADIO**: own stations as logo cards (play, edit, sort, delete), discover (top worldwide, Germany,
  genres, countries, recently played), search with the on-screen keyboard (radio-browser.info through
  verpixeld), star to save, the stream's current title with "Remember".
- **MUSIC**: YouTube Music search with thumbnails; play now, next or last; "Video on wall" or sound only. The
  queue lives in the service and moves on when a song ends by itself; a song verpixeld cannot play is
  skipped with a note. While something else plays, the queue waits until Next starts it. "Heard" and "Remembered" list the
  radio songs; tap one to search for it.
- **LIBRARY**: the media share; films play on the wall, music as sound.
- **WALL**: the wall live, wall on/off, visualizer, night mode, brightness; layouts as tiles (hold one to
  make it the default), running extensions with stop and restart.
- **CAMS**: go2rtc (Frigate) cameras as stills; tap for live (the `_sub` stream, "HD" for the main one).
  The list comes through the service (`/cam/*`), pictures and video straight from go2rtc. No screensaver here.
- **MORE**: sleep timer, A/V sync, alarm (window with hour and minute wheels, weekdays, station, volume,
  fade, "Try it"), which panels play the sound, screen brightness, light sensor, screensaver style, weather
  place, sound output, what the four keys do, Wi-Fi, the verpixeld and camera addresses.
- **Doorbell and smoke alarm** (`VALR` from verpixeld), over every page and the screensaver: the ring shows
  the door camera(s) live, "Hold to open" (only when verpixeld says the door can be opened) and "Done", which
  ends the ring on every panel; smoke pulses red and beeps every 3 s until "Silence" (this panel only). The
  service plays the gong and the beeps at full volume, also when the panel is muted; whatever plays pauses for
  them and goes on at its own volume. The alert goes when
  verpixeld ends it, or 15 s after verpixeld stopped sending it.
- Screensaver after 30 s without a touch, or a tap on the cover: the wall picture, cover with title and
  spectrum for music and radio, or a big clock with the date and the weather (open-meteo.com). The touch
  that ends it does nothing else (the click that follows is swallowed too).
- With several walls the header shows the name of the wall this panel controls. A tap opens a live picture of each
  wall to choose another one; the page then starts over with that wall's lists and stations. The sound does not move
  along (it is set in verpixeld); if it comes from another wall, the header says so. verpixeld keeps the choice.
- A verpixeld address set by hand on MORE replaces computer and port only. Which wall it is comes from verpixeld.
- Long names scroll back and forth; the WALL page marks the default layout.
- Wi-Fi through NetworkManager (`nmcli`) with an on-screen keyboard; the setup grants the service user the
  NetworkManager actions (polkit) and turns Wi-Fi power saving off.
- Backlight: own level × the wall's share ("Dim with wall" in verpixeld) × the room's light (sensor on).
- The page reloads itself when the service comes back after a deploy.

## Deploy

```powershell
.\deploy.ps1 -Setup                          # first time: service, kiosk, backlight, Wi-Fi rights, journal in RAM,
                                             # on a reTerminal also rotation, touch and keys (docs/reterminal.md)
.\deploy.ps1 -PanelHost <panel-ip>           # later: build linux-arm64, copy, restart
```

Settings: `~/.config/verpixeld-audio/settings.json` on the panel. Logs: `journalctl -u verpixeld-audio`.
The reTerminal-specific files are in [reterminal/](reterminal/); what they are for is in
[docs/reterminal.md](../docs/reterminal.md).

## Develop

`dotnet run` works on Windows too (no sound: without libasound it plays silently). Add `127.0.0.1` as a panel
in verpixeld and open `http://localhost:5000/`. Tests: `..\linux-tests`.
