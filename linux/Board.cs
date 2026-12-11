using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     The audio board: takes PixTone on UDP (sound and panel data on 7779, the wall picture on 7780),
///     plays the sound, answers panel buttons with VKEY to where the last VPLY came from, sends the spectrum
///     when the wall visualizer runs, and drives the screen's backlight and the device keys.
/// </summary>
public sealed class Board : IDisposable
{
    public const int PicturePort = 7780;

    public HostData Host { get; } = new();
    public AudioPlayer Audio { get; }
    public Spectrum Spectrum { get; } = new();
    public PanelSettings Settings { get; }
    public Backlight Backlight { get; } = new();
    public LightSensor Light { get; } = new();
    public HardwareKeys Keys { get; } = new();
    public DateTime Started { get; } = DateTime.UtcNow;
    public int UdpPort { get; }
    public int PicPort { get; }

    public Func<int>? UiClientsSource { get; set; }
    public int UiClients => UiClientsSource?.Invoke() ?? 0;

    /// <summary>The UI's screensaver is up (the backlight may dim further there later).</summary>
    public bool SaverOn { get; set; }

    private readonly string _settingsPath;
    private readonly ILogger _log;
    private readonly UdpClient _udp;
    private readonly UdpClient _pic;
    private readonly CancellationTokenSource _cts = new();
    private IPEndPoint? _ctl;
    private IPEndPoint? _pcmFrom;

    /// <summary>How often the sound's sender (address and port) changed, for /status.</summary>
    public long PcmSourceChanges { get; private set; }
    private DateTime _ctlAt = DateTime.MinValue;
    private byte _keySeq;
    private readonly object _sendGate = new();

    /// <summary>Raised when something the UI shows changed outside <see cref="Host" /> (volume, screen, output).</summary>
    public event Action? LocalChanged;

    /// <summary>
    ///     Asked first for the volume keys (step in percent, 0 = mute): true when verpixeld took it, so the
    ///     volume that is heard changes, also when another panel plays the sound.
    /// </summary>
    public Func<int, bool>? VolumeOverride { get; set; }

    /// <summary>A device key asked for the screensaver (wake or sleep), for the UI.</summary>
    public event Action? SaverRequested;

    public Board(PanelSettings settings, string settingsPath, ILogger log, int udpPort = PixToneProtocol.Port,
        int picPort = PicturePort)
    {
        Settings = settings;
        _settingsPath = settingsPath;
        _log = log;
        UdpPort = udpPort;
        PicPort = picPort;
        Audio = new AudioPlayer(settings.Output);
        Audio.SetVolume(settings.Volume, settings.Muted);
        Audio.Tap = Spectrum.Feed;
        _udp = Bind(udpPort);
        _pic = Bind(picPort);
        Host.VolumeRequested += (v, m) =>
        {
            // VVOL is applied in RAM only; the panel keeps its saved level for the next start.
            Audio.SetVolume(v, m);
            LocalChanged?.Invoke();
        };
        Host.Changed += ApplyBacklight;
        Spectrum.Updated += SendSpectrum;
        Keys.Pressed += OnDeviceKey;
    }

    private static UdpClient Bind(int port)
    {
        var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.ReceiveBufferSize = 1 << 20;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        if (OperatingSystem.IsWindows())
        {
            // Windows reports an ICMP "port unreachable" as an error on the next receive; ignore it.
            const int SIO_UDP_CONNRESET = -1744830452;
            udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
        }
        return udp;
    }

    public void Start()
    {
        _ = Task.Run(() => ReceiveLoop(_udp, true));
        _ = Task.Run(() => ReceiveLoop(_pic, false));
        _ = Task.Run(Housekeeping);
        Keys.Start(_cts.Token);
        ApplyBacklight();
        _log.LogInformation("Listening on UDP {Udp} (sound, panel) and {Pic} (picture)", UdpPort, PicPort);
    }

    /// <summary>verpixeld sent panel data within the last few seconds.</summary>
    public bool HostOnline => DateTime.UtcNow - _ctlAt < TimeSpan.FromSeconds(5);

    /// <summary>Where verpixeld's panel data comes from.</summary>
    public string? HostAddress => _ctl?.Address.ToString();

    private async Task ReceiveLoop(UdpClient udp, bool main)
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try
            {
                r = await udp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            try
            {
                var d = r.Buffer;
                if (d.Length < 4) continue;
                var magic = BinaryPrimitives.ReadUInt32LittleEndian(d);
                if (magic == PixToneProtocol.Magic)
                {
                    if (!main) continue;
                    // Diagnostics: more than one sender at a time interleaves two streams.
                    if (!r.RemoteEndPoint.Equals(_pcmFrom))
                    {
                        _pcmFrom = r.RemoteEndPoint;
                        PcmSourceChanges++;
                    }
                    Audio.Submit(d);
                    continue;
                }
                if (magic == PixToneProtocol.MagicPlay)
                {
                    // Keys go back to where the play state comes from (verpixeld listens on that socket).
                    _ctl = r.RemoteEndPoint;
                    _ctlAt = DateTime.UtcNow;
                }
                Host.Apply(d);
            }
            catch (Exception ex)
            {
                _log.LogDebug("datagram: {Message}", ex.Message);
            }
        }
    }

    /// <summary>A panel button to verpixeld, three times with one sequence, as the RP2350 boards do.</summary>
    public bool SendKey(PanelKey key, ushort arg = 0, byte generation = 0)
    {
        var to = _ctl;
        if (to == null) return false;
        var b = new byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(b, PixToneProtocol.MagicKey);
        b[4] = (byte)key;
        lock (_sendGate) b[5] = ++_keySeq;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), arg);
        b[8] = generation;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                try { await _udp.SendAsync(b, to).ConfigureAwait(false); }
                catch (Exception ex) { _log.LogDebug("key: {Message}", ex.Message); }
                await Task.Delay(25).ConfigureAwait(false);
            }
        });
        _log.LogInformation("key {Key} {Arg}", key, arg);
        return true;
    }

    private void SendSpectrum()
    {
        var to = _ctl;
        if (to == null || !Host.Flags.HasFlag(PanelFlags.Visualizer)) return;
        var levels = Spectrum.Snapshot();
        var b = new byte[6 + levels.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(b, PixToneProtocol.MagicSpectrum);
        b[4] = Spectrum.Sequence;
        b[5] = (byte)levels.Length;
        levels.CopyTo(b, 6);
        try { _udp.Send(b, b.Length, to); }
        catch { /* next time */ }
    }

    /// <summary>VALV once a second to verpixeld's control socket: online there even while /status is slow (Wi-Fi).</summary>
    private void SendAlive()
    {
        var to = _ctl;
        if (to == null) return;
        try { _udp.Send(PixToneProtocol.AlivePacket((uint)(DateTime.UtcNow - Started).TotalSeconds), to); }
        catch { /* next second */ }
    }

    // ---- doorbell and smoke (VALR): the sound here, the picture on the page ----
    private uint _alertSeen;
    private int _alertKindSeen, _beepTick;

    /// <summary>Smoke beeps silenced on this panel (until the next alarm).</summary>
    public bool AlertSilenced { get; private set; }

    public void SilenceAlert()
    {
        AlertSilenced = true;
        Audio.StopTones();
        LocalChanged?.Invoke();
    }

    /// <summary>A gong for a new ring, three beeps every 3 s for smoke until silenced; quiet when it is over.</summary>
    private void TrackAlert(int tick)
    {
        var kind = Host.AlertNow;
        if (kind == 0)
        {
            if (_alertKindSeen != 0)
            {
                Audio.StopTones();
                LocalChanged?.Invoke();
            }
            _alertKindSeen = 0;
            AlertSilenced = false;
            return;
        }
        if (Host.AlertId != _alertSeen || kind != _alertKindSeen)
        {
            _alertSeen = Host.AlertId;
            _alertKindSeen = kind;
            AlertSilenced = false;
            _beepTick = tick;
            if (kind == 1) Gong();
            else Beeps();
            LocalChanged?.Invoke();
        }
        else if (kind == 2 && !AlertSilenced && tick - _beepTick >= 60)
        {
            _beepTick = tick;
            Beeps();
        }
    }

    /// <summary>A quiet test alert (flag bit 7) goes the whole way to the sound card, as silence.</summary>
    private float ToneHz(float hz) => (Host.AlertFlags & 0x80) != 0 ? 0 : hz;

    private void Gong()
    {
        Audio.Tone(ToneHz(659.25f), 380);
        Audio.Tone(ToneHz(523.25f), 700);
    }

    private void Beeps()
    {
        for (var i = 0; i < 3; i++)
        {
            Audio.Tone(ToneHz(2900), 420);
            Audio.Tone(0, 180);
        }
    }

    // ---- volume, screen, output, keys ------------------------------------------------------

    public void SetVolume(int volume, bool? muted = null)
    {
        Settings.Volume = Math.Clamp(volume, 0, 100);
        if (muted.HasValue) Settings.Muted = muted.Value;
        Audio.SetVolume(Settings.Volume, Settings.Muted);
        Save();
        LocalChanged?.Invoke();
    }

    public void ToggleMute() => SetVolume(Audio.Volume, !Audio.Muted);

    public void SetScreen(int percent)
    {
        Settings.ScreenBrightness = Math.Clamp(percent, 5, 100);
        Save();
        ApplyBacklight();
        LocalChanged?.Invoke();
    }

    public void SetOutput(string device)
    {
        Settings.Output = device ?? "";
        Audio.SetDevice(Settings.Output);
        Save();
        _log.LogInformation("Output {Device}", string.IsNullOrEmpty(Settings.Output) ? "default" : Settings.Output);
        LocalChanged?.Invoke();
    }

    public void Update(Action<PanelSettings> change)
    {
        change(Settings);
        Settings.Clean();
        Save();
        LocalChanged?.Invoke();
    }

    /// <summary>
    ///     The panel's own level, times the wall's share when verpixeld dims the panel with the wall, times the
    ///     room's light when the light sensor is on.
    /// </summary>
    public double ScreenPercent =>
        Settings.ScreenBrightness * (Host.PanelBrightness > 0 ? Host.PanelBrightness / 100.0 : 1.0) *
        (Settings.AutoBrightness && Light.Present ? _lightFactor : 1.0);

    /// <summary>The light sensor's share, smoothed: 1 in daylight, down to <see cref="PanelSettings.AutoMinimum" /> in the dark.</summary>
    private double _lightFactor = 1.0;

    public double LightFactor => _lightFactor;

    /// <summary>
    ///     Share for a lux reading on a logarithmic scale: 300 lx and more is full, 1 lx and less the minimum.
    ///     The eye judges brightness roughly logarithmically, so each step of the room feels like a step on screen.
    /// </summary>
    internal static double LightShare(double lux, double minimum)
    {
        var t = Math.Clamp(Math.Log10(Math.Max(lux, 1)) / Math.Log10(300), 0, 1);
        return minimum + (1 - minimum) * t;
    }

    private void ApplyBacklight() => Backlight.Set(ScreenPercent);

    /// <summary>Follows the light sensor, slowly (about 3 s), so a hand over the sensor does not flicker the screen.</summary>
    private void TrackLight()
    {
        if (!Settings.AutoBrightness || Light.Lux is not { } lux)
        {
            if (_lightFactor == 1.0) return;
            _lightFactor = 1.0;
        }
        else
        {
            var target = LightShare(lux, Settings.AutoMinimum / 100.0);
            var next = _lightFactor + (target - _lightFactor) * 0.15;
            if (Math.Abs(next - target) < 0.005) next = target;
            if (Math.Abs(next - _lightFactor) < 0.001) return;
            _lightFactor = next;
        }
        ApplyBacklight();
    }

    private void OnDeviceKey(int index)
    {
        var action = index < Settings.Keys.Length ? Settings.Keys[index] : "none";
        switch (action)
        {
            case "voldown":
                if (VolumeOverride?.Invoke(-5) != true) SetVolume(Audio.Volume - 5);
                break;
            case "volup":
                if (VolumeOverride?.Invoke(5) != true) SetVolume(Audio.Volume + 5);
                break;
            case "mute":
                if (VolumeOverride?.Invoke(0) != true) ToggleMute();
                break;
            case "playpause": SendKey(PanelKey.PlayPause); break;
            case "stop": SendKey(PanelKey.Stop); break;
            case "prev": SendKey(PanelKey.Previous); break;
            case "next":
                // verpixeld plays the music queue's next song when it has one.
                SendKey(PanelKey.Next);
                break;
            case "wallpower": SendKey(PanelKey.WallPower); break;
            case "saver": SaverRequested?.Invoke(); break;
        }
    }

    private void Save()
    {
        try { Settings.Save(_settingsPath); }
        catch (Exception ex) { _log.LogWarning("settings: {Message}", ex.Message); }
    }

    /// <summary>Lets the spectrum fall when nothing plays, and follows the light sensor twice a second.</summary>
    private async Task Housekeeping()
    {
        var tick = 0;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(50, _cts.Token).ConfigureAwait(false);
                if (!Audio.Live && Spectrum.Levels.Any(l => l > 0)) Spectrum.Decay();
                if (++tick % 10 == 0) TrackLight();
                if (tick % 20 == 0) SendAlive();
                TrackAlert(tick);
            }
            catch (OperationCanceledException) { return; }
            catch { /* keep going */ }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
        _pic.Dispose();
        Audio.Dispose();
    }
}
