# verpixeld-audio on the ESP32-P4 (KIT-D): plan

Status 2026-11-30: preparation. The hardware arrives in mid-December 2026; nothing has run on the board yet.
Since the first version of this plan (2026-11-23) the reTerminal board went live. Most of the host side the
P4 needs exists now, and the reTerminal taught us how audio and pictures behave on Wi-Fi.

## Hardware

Waveshare **ESP32-P4-NANO-WIFI6-DB-KIT-D** (SKU 35559):

| Part | Detail | Still to verify on the board |
| --- | --- | --- |
| SoC | ESP32-P4NRW32X, 32 MB PSRAM, 16 MB flash | |
| Radio | ESP32-C5-MINI-1U, Wi-Fi 6 2.4 + 5 GHz, external antenna | C5 slave firmware version (esp-hosted) |
| Ethernet | 100 Mbit RJ45, PoE module in the kit | PHY type |
| Display | 10.1" MIPI-DSI 800×1280 portrait, GT9271 touch | LCD controller and init sequence (Waveshare BSP) |
| Audio | onboard codec, mic, one 8 Ω 2 W speaker | codec chip (likely ES8311 mono + NS4150 amp) |
| Header | 2 × 13 pins, 28 GPIOs | which pins are free for the WM8960 |

## Goals

1. **Wi-Fi first.** 5 GHz is the normal case. Ethernet with PoE is the fallback.
2. Same behaviour as the reTerminal: clean sound in sync with the wall, a fluid full-size wall picture in the
   screensaver, the same menu.
3. A full touch menu, including Wi-Fi scan and connect.
4. Optional stereo through the existing SeenGreat WM8960 (wired, not stacked).

## What already exists (host and protocol)

Built for the reTerminal; the P4 uses it as is.

| Piece | State | Where |
| --- | --- | --- |
| Several panels at once | done: verpixeld keeps a panel list, each with its own "Sound" switch; an offline panel no longer slows the others | `PixToneOutputService`, `PixTone:Panels` |
| JPEG wall picture `VJPG` | done: full panel resolution, quality 75, sent to UDP port `pic` (7780) when `/status` has `"jpg":1` | see format below |
| Long list names `VLSX` | done: 96-byte names, 12 per packet | favorites, layouts |
| Host web address `VAPI` | done: verpixeld tells the panels its URL (learnt from browser requests) | panels use the verpixeld API with it |
| Default layout marker | done: `VLST` byte 10 | WALL page |
| Panel brightness share | done: `VSET` byte 13 | |
| Board latency | done: `/status` reports `"lat"` (current jitter target in ms) | host does not use it yet |
| Read-ahead on the host | done: 4 s, so bursty sources (YouTube) do not stutter on the panels | `PixToneSender` |

**`VJPG` format:** `'VJPG'`, frame u8, index u8, count u8, pad u8, width u16, height u16, total bytes u32, then
up to 1400 bytes of the file. Piece *i* starts at *i* × 1400. A frame missing a piece is dropped; the next
one comes 33 ms later. On reTerminal Wi-Fi this gives about 27 fps, on LAN 30 fps. On the P4 the hardware
JPEG decoder takes it, PPA scales and rotates.

## Wi-Fi audio: what the reTerminal taught us

| Topic | Pico boards | reTerminal (done) | P4 |
| --- | --- | --- | --- |
| Wi-Fi power save | n/a (LAN) | off; it was the main cause of dropouts | `WIFI_PS_NONE` always |
| Jitter buffer | fixed 85 ms + 85 ms DMA | adaptive: starts at 65 ms, +30 ms per underrun up to 300 ms; underruns in the first 3 s do not count | same algorithm, ring in PSRAM (port `AudioPlayer.cs`) |
| Late packets | played late | dropped when > 50 ms behind, so the delay cannot grow | same |
| Lost / reordered packets | appended in arrival order | placed by arrival | place by `sampleIndex`, conceal a gap with a short fade |
| Clock drift | ring slowly over/underruns | drop or repeat one sample | same, or a small resampler |
| Reported latency | none | `"lat"` in `/status` | same |

The reTerminal measured jitter up to 144 ms on a busy 2.4 GHz access point; 5 GHz with the C5 should do better.

## Still to do in PixTone and verpixeld

Backwards compatible: old boards ignore unknown magics and fields.

- **Latency alignment (`VLAT`, shared with the ESP32 speaker plan):** verpixeld takes the largest `lat` of the
  sound panels for A/V sync and tells the faster boards the target, so several boards in one room play together.
- **Screen class in `/status`:** `"screen"` = 0 (speaker), small text screen, or full screen, so verpixeld
  only sends what a board can show. The P4 sends `"jpg":1` plus its size.
- **Feedback with lost packets:** the board counts gaps by `sampleIndex`; `PixToneSender` could raise its
  read-ahead or warn in the web UI.
- **Stable address:** DHCP reservation, or mDNS (`audio-xxxxxx.local`), so switching between Wi-Fi and Ethernet
  keeps the panel in verpixeld's list.

## Menu

The reTerminal menu is a web page served by the Linux panel service, shown in Chromium. The P4 has no browser,
so the menu is **LVGL 9**, built after the same pages. It talks to verpixeld directly through the address from
`VAPI` (HTTPS with the self-signed certificate: skip verification, as the reTerminal does).

| Page | Content | Data |
| --- | --- | --- |
| PLAY | cover in high resolution, title, time, transport, volume, Shuffle/Repeat, Remember with feedback, audio track choice, what plays next | PixTone + `/api/media/status`, `/api/media/current-thumbnail` |
| FAVS | cards with picture and name, the playing one marked | `/api/favorites` (thumbnails as JPEG) |
| RADIO | genres A–Z, search, stations with logo | verpixeld radio API |
| MUSIC | search songs / music videos, queue, "Video on wall" switch any time, Heard (grouped by station), Remembered | `/api/music/*`, `/api/songs` |
| LIBRARY | folders with covers (Jellyfin `folder.jpg`/`logo.png` first), film titles from `.nfo` | `/api/media/cover` |
| WALL | layouts with the default marked, wall on/off, visualizer, brightness | PixTone lists |
| CAMS | camera grid with stills, tap for live view | go2rtc `/api/frame.jpeg`, `/api/stream.mjpeg` (hardware JPEG decoder) |
| MORE | Wi-Fi, Ethernet, audio (output, buffer, stats), display, sleep timer, alarm, weather, system, OTA | local + open-meteo |

UI rules learnt on the 3.5" and the reTerminal:
- The tap that ends the screensaver is swallowed; it must not press what lies under it.
- A tap on the cover opens the screensaver; the screensaver shows the spectrum.
- Long names scroll (marquee) instead of being cut.
- No horizontal scrolling anywhere; lists scroll with the finger.

**Decision before the menu:** the music queue and the weather live in the Linux panel service today
(`MusicQueue.cs`, `WeatherService.cs`). For the P4, and for an Android tablet that only runs a browser, they
should move into **verpixeld** (one queue for all panels, `/api/music/queue`). Then the P4 only shows it.

## Firmware stack

- **ESP-IDF 5.5+**, its own project at `verpixeld-audio/verpixeld_audio_p4/`. It is not an Arduino sketch.
- Wi-Fi: `esp_wifi_remote` + `esp_hosted` over SDIO to the C5, power save off.
- Ethernet: `esp_eth` on the internal EMAC. Both interfaces may be up; the route prefers Ethernet when a cable has link.
- UI: LVGL 9 through `esp_lvgl_port`, DSI via the Waveshare BSP, rotation via PPA (hardware).
- Pictures: hardware JPEG decoder for the wall picture, covers, favorites and cameras.
- Audio: I2S DMA to the onboard codec (downmix L+R to mono) or to the WM8960 (I2S slave; the codec is master with
  its own 24.576 MHz oscillator, as on the Pico).
- Spectrum: 28 bands from the played PCM (as `Spectrum.cs`), sent to the host as `VSPC` for the wall visualizer.
- Settings in NVS. No flash writes while audio is playing.
- OTA over the web page on port 5000 (`curl -H "Expect:" --data-binary @fw.bin http://<ip>:5000/update`).

## Milestones

1. Bring-up: display + touch + LVGL hello; Ethernet DHCP; Wi-Fi via the C5 on 5 GHz.
2. Audio: PixTone → adaptive jitter buffer → I2S → onboard speaker; `/status` with `lat`, `jpg`, `pic`.
3. Screensaver: `VJPG` wall picture at full fps, cover, clock, spectrum.
4. PLAY and WALL pages from PixTone alone (no API needed).
5. Music queue moved into verpixeld; then FAVS, RADIO, MUSIC, LIBRARY over the API.
6. CAMS, MORE (Wi-Fi scan/connect, audio stats, OTA).
7. `VLAT` latency alignment with the other boards; WM8960 option.

## Open decisions

- Mount orientation: landscape 1280×800 (fits the wall picture better) or portrait 800×1280.
- Is the onboard speaker enough, or is the WM8960 the default output?
- Queue in verpixeld (recommended) or a copy of `MusicQueue` in the P4 firmware.
