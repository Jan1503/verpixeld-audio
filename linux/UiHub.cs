using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     The panel page's WebSocket. To the page: the state as JSON (on change and every second) and binary
///     frames for cover (1), wall picture (2) and spectrum (3). From the page: buttons and settings as JSON.
/// </summary>
public sealed class UiHub
{
    private readonly Board _board;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<int, Channel<(bool Text, byte[] Data)>> _clients = new();
    private int _nextId;
    private volatile bool _dirty = true;
    private long _sentSpectrum;
    private readonly WifiService _wifi;
    private readonly HostApi _api;
    private readonly MusicQueue _queue;
    private readonly WeatherService _weather;

    public UiHub(Board board, ILogger log, HostApi api, MusicQueue queue, WeatherService weather)
    {
        _board = board;
        _log = log;
        _api = api;
        _queue = queue;
        _weather = weather;
        _wifi = new WifiService(log);
        _ = Task.Run(() => _wifi.BandGuardAsync(CancellationToken.None));
        queue.Changed += () => _dirty = true;
        queue.Notice += text => Broadcast(true, Encoding.UTF8.GetBytes(
            new JsonObject { ["t"] = "toast", ["msg"] = text, ["bad"] = true }.ToJsonString()));
        weather.Changed += () => _dirty = true;
        board.Host.Changed += () => _dirty = true;
        board.LocalChanged += () => _dirty = true;
        board.Host.CoverChanged += () => Broadcast(false, CoverFrame());
        board.Host.PictureChanged += () =>
        {
            if (_board.Host.LastPicture is { } p) Broadcast(false, PictureFrame(p));
        };
        board.Host.JpegChanged += () =>
        {
            if (_board.Host.LastJpeg is { } j) Broadcast(false, JpegFrame(j));
        };
        board.Spectrum.Updated += () =>
        {
            // About 20 a second is plenty for the screen.
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _sentSpectrum) < 45) return;
            Interlocked.Exchange(ref _sentSpectrum, now);
            var levels = _board.Spectrum.Snapshot();
            var frame = new byte[1 + levels.Length];
            frame[0] = 3;
            levels.CopyTo(frame, 1);
            Broadcast(false, frame);
        };
        board.SaverRequested += () => Broadcast(true, Encoding.UTF8.GetBytes("{\"t\":\"saver\"}"));
        board.UiClientsSource = () => _clients.Count;
        _ = Task.Run(Pump);
    }

    public int Clients => _clients.Count;

    private async Task Pump()
    {
        var last = DateTime.MinValue;
        while (true)
        {
            await Task.Delay(100).ConfigureAwait(false);
            if (_clients.IsEmpty) continue;
            if (!_dirty && DateTime.UtcNow - last < TimeSpan.FromSeconds(1)) continue;
            _dirty = false;
            last = DateTime.UtcNow;
            try { Broadcast(true, Encoding.UTF8.GetBytes(StateJson().ToJsonString())); }
            catch (Exception ex) { _log.LogWarning("state: {Message}", ex.Message); }
        }
    }

    private void Broadcast(bool text, byte[] data)
    {
        foreach (var c in _clients.Values) c.Writer.TryWrite((text, data));
    }

    public async Task Serve(WebSocket ws, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var channel = Channel.CreateBounded<(bool, byte[])>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _clients[id] = channel;
        // Everything the page needs at once.
        channel.Writer.TryWrite((true, Encoding.UTF8.GetBytes(StateJson().ToJsonString())));
        channel.Writer.TryWrite((false, CoverFrame()));
        if (_board.Host.LastPicture is { } pic) channel.Writer.TryWrite((false, PictureFrame(pic)));
        if (_board.Host.LastJpeg is { } jpg) channel.Writer.TryWrite((false, JpegFrame(jpg)));

        var sender = Task.Run(async () =>
        {
            try
            {
                await foreach (var (text, data) in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                    await ws.SendAsync(data, text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, ct)
                        .ConfigureAwait(false);
            }
            catch { /* closed */ }
        }, ct);

        var buf = new byte[8192];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buf, 0, r.Count);
                } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.MessageType == WebSocketMessageType.Text) Handle(Encoding.UTF8.GetString(ms.ToArray()));
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            channel.Writer.TryComplete();
            await sender.ConfigureAwait(false);
        }
    }

    /// <summary>A message from the page.</summary>
    internal void Handle(string json)
    {
        try
        {
            var m = JsonNode.Parse(json);
            if (m == null) return;
            switch ((string?)m["t"])
            {
                case "key":
                    _board.SendKey((PanelKey)(int)(m["key"] ?? 0), (ushort)(int)(m["arg"] ?? 0), (byte)(int)(m["gen"] ?? 0));
                    break;
                case "vol":
                    _board.SetVolume((int)(m["v"] ?? 0));
                    break;
                case "mute":
                    _board.ToggleMute();
                    break;
                case "silence":
                    _board.SilenceAlert();
                    break;
                case "screen":
                    _board.SetScreen((int)(m["v"] ?? 80));
                    break;
                case "output":
                    _board.SetOutput((string?)m["dev"] ?? "");
                    break;
                case "saver":
                    _board.SaverOn = (bool)(m["on"] ?? false);
                    break;
                case "wifi":
                    _ = Task.Run(() => Wifi(m));
                    break;
                case "log":
                    // Errors from the kiosk page, so they show in the journal.
                    _log.LogWarning("page: {Message}", ((string?)m["msg"] ?? "").ReplaceLineEndings(" "));
                    break;
                case "queue":
                    _ = Task.Run(() => Queue(m));
                    break;
                case "set":
                    _board.Update(s =>
                    {
                        if (m["saverSpectrum"] is { } sp) s.SaverSpectrum = (bool)sp;
                        if (m["saverSeconds"] is { } ss) s.SaverSeconds = (int)ss;
                        if (m["autoBrightness"] is { } ab) s.AutoBrightness = (bool)ab;
                        if (m["autoMinimum"] is { } am) s.AutoMinimum = (int)am;
                        if (m["keys"] is JsonArray keys) s.Keys = keys.Select(k => (string?)k ?? "none").ToArray();
                        if (m["name"] is { } n) s.Name = ((string?)n ?? "").Trim();
                        if (m["vpUrl"] is { } vp) s.VerpixeldUrl = (string?)vp ?? "";
                        if (m["camUrl"] is { } cam) s.CamerasUrl = (string?)cam ?? "";
                        if (m["saverMode"] is { } sm) s.SaverMode = (string?)sm ?? "auto";
                        if (m["weatherPlace"] is { } wp)
                        {
                            s.WeatherPlace = (string?)wp ?? "";
                            s.WeatherLat = (double?)m["weatherLat"] ?? 0;
                            s.WeatherLon = (double?)m["weatherLon"] ?? 0;
                            _weather.Refresh();
                        }
                    });
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug("ui message: {Message}", ex.Message);
        }
    }

    /// <summary>The music queue: add (now, next, last), remove, clear, skip.</summary>
    private async Task Queue(JsonNode m)
    {
        try
        {
            switch ((string?)m["op"])
            {
                case "add":
                    var item = new MusicQueue.Item((string?)m["id"] ?? "", (string?)m["url"] ?? "",
                        (string?)m["title"] ?? "", (string?)m["artist"] ?? "", (string?)m["duration"],
                        (bool?)m["video"] ?? false);
                    if (item.Url.Length > 0) await _queue.Add(item, (string?)m["where"] ?? "last");
                    break;
                case "remove":
                    await _queue.Remove((int?)m["index"] ?? -1);
                    break;
                case "clear":
                    await _queue.Clear();
                    break;
                case "skip":
                    await _queue.Skip();
                    break;
                case "video":
                    await _queue.SetVideo((bool?)m["on"] ?? false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning("queue: {Message}", ex.Message);
        }
    }

    /// <summary>Wi-Fi requests from the MORE page; the answer goes to every page as {t:"wifi"}.</summary>
    private async Task Wifi(JsonNode m)
    {
        try
        {
            var op = (string?)m["op"] ?? "status";
            var reply = new JsonObject { ["t"] = "wifi", ["op"] = op };
            switch (op)
            {
                case "scan":
                    reply["networks"] = await _wifi.ScanAsync();
                    break;
                case "connect":
                {
                    var (ok, msg) = await _wifi.ConnectAsync((string?)m["ssid"] ?? "", (string?)m["password"]);
                    reply["ok"] = ok;
                    reply["msg"] = msg;
                    break;
                }
                case "forget":
                {
                    var (ok, msg) = await _wifi.ForgetAsync((string?)m["ssid"] ?? "");
                    reply["ok"] = ok;
                    reply["msg"] = msg;
                    break;
                }
                case "radio":
                    reply["ok"] = await _wifi.RadioAsync((bool)(m["on"] ?? true));
                    break;
            }
            reply["status"] = await _wifi.StatusAsync();
            Broadcast(true, Encoding.UTF8.GetBytes(reply.ToJsonString()));
        }
        catch (Exception ex)
        {
            _log.LogWarning("wifi: {Message}", ex.Message);
        }
    }

    internal JsonObject StateJson()
    {
        var h = _board.Host;
        var lists = new JsonArray();
        for (var id = 1; id <= 3; id++)
        {
            var l = h.List(id);
            lists.Add(new JsonObject
            {
                ["id"] = id,
                ["gen"] = l.Generation,
                ["active"] = l.Active,
                ["def"] = l.Default,
                ["names"] = new JsonArray(l.Complete.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray())
            });
        }
        var time = h.HostTime();
        return new JsonObject
        {
            ["t"] = "state",
            ["online"] = _board.HostOnline,
            ["state"] = (int)h.State,
            ["playFlags"] = (int)h.PlayFlags,
            ["pos"] = h.ExpectedPositionMs(),
            ["dur"] = h.DurationMs,
            ["title"] = h.Title,
            ["flags"] = (int)h.Flags,
            ["wallBrightness"] = h.WallBrightness,
            ["sleep"] = h.SleepMinutes,
            ["sync"] = h.SyncMs,
            ["alarmMinute"] = h.AlarmMinute,
            ["alarmDays"] = h.AlarmDays,
            ["panelFactor"] = h.PanelBrightness,
            ["fill"] = h.Fill,
            ["alert"] = h.AlertNow == 0 ? null : new JsonObject
            {
                ["kind"] = h.AlertNow,
                ["id"] = h.AlertId,
                ["flags"] = h.AlertFlags,
                ["text"] = h.AlertText,
                ["silenced"] = _board.AlertSilenced
            },
            ["clock"] = time?.ToString("HH:mm:ss"),
            ["lists"] = lists,
            ["vol"] = _board.Audio.Volume,
            ["muted"] = _board.Audio.Muted,
            ["screen"] = _board.Settings.ScreenBrightness,
            ["screenNow"] = Math.Round(_board.ScreenPercent),
            ["output"] = _board.Settings.Output,
            ["outputs"] = new JsonArray(AudioPlayer.Cards()
                .Select(c => (JsonNode)new JsonObject { ["dev"] = c.Device, ["label"] = c.Label }).ToArray()),
            ["audioError"] = _board.Audio.Error,
            ["live"] = _board.Audio.Live,
            ["underruns"] = _board.Audio.Underruns,
            ["saverSpectrum"] = _board.Settings.SaverSpectrum,
            ["saverSeconds"] = _board.Settings.SaverSeconds,
            ["keys"] = new JsonArray(_board.Settings.Keys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()),
            ["keyActions"] = new JsonArray(PanelSettings.KeyActions.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()),
            ["lux"] = _board.Light.Lux is { } lux ? Math.Round(lux) : null,
            ["lightSensor"] = _board.Light.Present,
            ["autoBrightness"] = _board.Settings.AutoBrightness,
            ["autoMinimum"] = _board.Settings.AutoMinimum,
            ["lightShare"] = Math.Round(_board.LightFactor * 100),
            ["name"] = Status.Name(_board),
            ["ip"] = Status.LocalIp(),
            ["version"] = Status.Version,
            ["vpUrl"] = _api.BaseUrl,
            ["vpUrlSet"] = _board.Settings.VerpixeldUrl,
            ["camUrl"] = _api.CamerasUrl,
            ["camUrlSet"] = _board.Settings.CamerasUrl,
            ["saverMode"] = _board.Settings.SaverMode,
            ["weatherPlace"] = _board.Settings.WeatherPlace,
            ["weather"] = _weather.Now?.DeepClone(),
            ["queue"] = _queue.Json()
        };
    }

    private byte[] CoverFrame()
    {
        var cover = _board.Host.Cover;
        if (cover == null) return [1];
        var frame = new byte[1 + cover.Length];
        frame[0] = 1;
        cover.CopyTo(frame, 1);
        return frame;
    }

    /// <summary>Type 4: width u16, height u16, then the JPEG file.</summary>
    private static byte[] JpegFrame(HostData.JpegPicture j)
    {
        var frame = new byte[5 + j.Data.Length];
        frame[0] = 4;
        BitConverter.TryWriteBytes(frame.AsSpan(1), (ushort)j.Width);
        BitConverter.TryWriteBytes(frame.AsSpan(3), (ushort)j.Height);
        j.Data.CopyTo(frame, 5);
        return frame;
    }

    private static byte[] PictureFrame(HostData.Picture p)
    {
        var frame = new byte[9 + p.Rgb565.Length];
        frame[0] = 2;
        BitConverter.TryWriteBytes(frame.AsSpan(1), (ushort)p.Width);
        BitConverter.TryWriteBytes(frame.AsSpan(3), (ushort)p.Height);
        BitConverter.TryWriteBytes(frame.AsSpan(5), (ushort)p.OriginY);
        BitConverter.TryWriteBytes(frame.AsSpan(7), (ushort)p.Rows);
        p.Rgb565.CopyTo(frame, 9);
        return frame;
    }
}
