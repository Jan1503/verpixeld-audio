# verpixeld audio board for Linux

The verpixeld audio board as a .NET service, for a reTerminal (CM4) or any Raspberry Pi. To verpixeld it
looks like the RP2350 boards:

- `GET /status` on TCP 5000 (`kind` = `verpixeld-audio`, `board` = `linux`, `jpg` = 1)
- sound and panel data on UDP 7779, the wall picture on UDP 7780 (`pic` in `/status`)
- the wall picture as JPEG in the wall's real size (`VJPG`), not the 480-wide RGB565 of the small boards
- list names up to 95 bytes (`VLSX`) next to the 27-byte ones
- panel buttons go back as `VKEY` to where the last `VPLY` came from; with the wall visualizer on it sends
  `VSPC` (28 bands from what it plays)

## Sound

ALSA through `libasound`: any card, e.g. a MAX98357A on I2S (`dtoverlay=max98357a`) or a USB DAC; the
output is chosen on the panel (MORE). Packets go into a queue; a thread writes them to the device:

- 30 ms are queued before playing starts. An empty queue is normal for a moment (the next packet is on its
  way): the writer waits while the device still has sound. Only a device about to run dry counts as an
  underrun, and then the cushion is built up again.
- Host and device clocks drift: queue plus device delay is held at about 65 ms by dropping or repeating one
  frame per packet when it is more than 15 ms off.
- Between streams it writes silence for 8 s (no amplifier pop), then closes the device.
- `/status` shows `fill`, `underrun`, `overrun`, `jumps` (index jumps), `maxGap` (longest gap between packets
  in the last 5 s) and `senders` for diagnosis.

## Panel page

`wwwroot/`, shown by Chromium in kiosk mode, 1280×720 landscape: PLAY, FAVS, RADIO, WALL, MORE.

- Screensaver after 30 s without a touch, or a tap on the cover: clock with the wall picture, or cover,
  title and spectrum for music and radio. The touch that ends it does nothing else (the click that follows
  is swallowed too).
- Long list names scroll back and forth; the WALL page marks the default layout.
- MORE: sleep timer, A/V sync, alarm, screen brightness, light sensor ("In the dark" share), screensaver,
  sound output, what the four keys do, Wi-Fi.
- Wi-Fi through NetworkManager (`nmcli`) with an on-screen keyboard; the setup grants the service user the
  NetworkManager actions (polkit) and turns Wi-Fi power saving off.
- Backlight: own level × the wall's share ("Dim with wall" in verpixeld) × the room's light (sensor on).
- The page reloads itself when the service comes back after a deploy.

## Deploy

```powershell
.\deploy.ps1 -Setup                          # first time: service, kiosk, backlight, Wi-Fi rights, journal in RAM,
                                             # on a reTerminal also rotation, touch and keys (docs/reterminal.md)
.\deploy.ps1 -PanelHost 192.168.10.69        # later: build linux-arm64, copy, restart
```

Settings: `~/.config/verpixeld-audio/settings.json` on the panel. Logs: `journalctl -u verpixeld-audio`.
The reTerminal-specific files are in [reterminal/](reterminal/); what they are for is in
[docs/reterminal.md](../docs/reterminal.md).

## Develop

`dotnet run` works on Windows too (no sound: without libasound it plays silently). Add `127.0.0.1` as a panel
in verpixeld and open `http://localhost:5000/`. Tests: `..\linux-tests`.
