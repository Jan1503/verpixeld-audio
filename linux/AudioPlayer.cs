using System.Buffers.Binary;
using System.Runtime.InteropServices;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     Plays the PixTone stream through ALSA. Packets go into a small queue; a thread writes them to the
///     device, which paces it. Host and device clocks drift apart, so the total delay (queue plus ALSA
///     buffer) is held near <see cref="TargetMs" /> by dropping or repeating a single frame now and then.
///     After a short gap it keeps writing silence for a while, so the I2S amplifier does not pop on every
///     pause. Without libasound (Windows, tests) it runs silently on a timer.
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    /// <summary>Delay the device itself adds on top of the cushion (ALSA buffer), roughly.</summary>
    private const int DeviceMs = 35;

    /// <summary>
    ///     The cushion for network jitter, in ms: 30 on a cable. Every underrun adds 30 (Wi-Fi with a far
    ///     access point needs 100–250), up to 300; a minute without one takes 10 off again.
    /// </summary>
    public int CushionMs { get; private set; } = MinCushionMs;
    private const int MinCushionMs = 30, MaxCushionMs = 300;
    private DateTime _lastUnderrun = DateTime.MinValue, _lastShrink = DateTime.UtcNow;

    /// <summary>Total delay from packet to speaker the player aims for (for /status).</summary>
    public int TargetMs => CushionMs + DeviceMs;

    private void GrowCushion()
    {
        _lastUnderrun = DateTime.UtcNow;
        CushionMs = Math.Min(MaxCushionMs, CushionMs + 30);
    }

    private void ShrinkCushion()
    {
        var now = DateTime.UtcNow;
        if (CushionMs <= MinCushionMs || now - _lastUnderrun < TimeSpan.FromMinutes(1) ||
            now - _lastShrink < TimeSpan.FromMinutes(1)) return;
        _lastShrink = now;
        CushionMs = Math.Max(MinCushionMs, CushionMs - 10);
    }
    private const int Rate = 48000;
    private const int Frames = PixToneProtocol.FramesPerPacket;
    private const int SilenceKeepMs = 8000;

    private readonly object _gate = new();
    private readonly Queue<byte[]> _queue = new();
    private readonly Thread _thread;
    private volatile bool _stop;
    private string _device;
    private volatile bool _reopen;

    public int Volume { get; private set; } = 70;
    public bool Muted { get; private set; }

    public long Underruns { get; private set; }
    public long Overruns { get; private set; }
    public long Packets { get; private set; }

    /// <summary>Sample index jumps and restarts (discontinuity flag), for /status.</summary>
    public long Jumps { get; private set; }

    /// <summary>Longest gap between two packets in the last few seconds, in ms, for /status.</summary>
    public int MaxGapMs { get; private set; }
    private DateTime _gapWindow = DateTime.UtcNow;
    private int _gapMax;
    public DateTime LastPacket { get; private set; } = DateTime.MinValue;
    public bool Live => DateTime.UtcNow - LastPacket < TimeSpan.FromMilliseconds(250);
    public string? Error { get; private set; }
    /// <summary>The chosen device; empty for the default.</summary>
    public string Device => _device;

    /// <summary>The card that plays because the default could not be opened.</summary>
    private volatile string? _fallback;
    public string? Fallback => _fallback;

    /// <summary>Every block that is played, as mono floats, for the spectrum.</summary>
    public Action<float[]>? Tap { get; set; }

    private uint _nextIndex;
    private bool _haveIndex;

    public AudioPlayer(string device)
    {
        _device = device;
        _thread = new Thread(Run) { IsBackground = true, Name = "alsa", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void SetVolume(int volume, bool muted)
    {
        Volume = Math.Clamp(volume, 0, 100);
        Muted = muted;
    }

    public void SetDevice(string device)
    {
        _device = device ?? "";
        _reopen = true;
    }

    /// <summary>One PTON datagram (header and PCM).</summary>
    public void Submit(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length < PixToneProtocol.HeaderBytes + 4) return;
        var index = BinaryPrimitives.ReadUInt32LittleEndian(datagram[8..]);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(datagram[12..]);
        var pcm = datagram[PixToneProtocol.HeaderBytes..];
        pcm = pcm[..(pcm.Length & ~3)];
        lock (_gate)
        {
            // A discontinuity (new stream, seek) or a jump in the sample index: start fresh.
            if ((flags & PixToneProtocol.FlagDiscontinuity) != 0 || !_haveIndex || index != _nextIndex)
            {
                Jumps++;
                if ((flags & PixToneProtocol.FlagDiscontinuity) != 0 || index < _nextIndex ||
                    index - _nextIndex > Rate / 2)
                    _queue.Clear();
            }
            _nextIndex = index + (uint)(pcm.Length / 4);
            _haveIndex = true;
            // More than half a second queued: the device is not draining. Keep the newest.
            while (_queue.Count > Rate / 2 / Frames)
            {
                _queue.Dequeue();
                Overruns++;
            }
            _queue.Enqueue(pcm.ToArray());
            Packets++;
            var now = DateTime.UtcNow;
            var gap = (int)(now - LastPacket).TotalMilliseconds;
            if (gap < 5000) _gapMax = Math.Max(_gapMax, gap);
            if ((now - _gapWindow).TotalSeconds >= 5)
            {
                MaxGapMs = _gapMax;
                _gapMax = 0;
                _gapWindow = now;
            }
            LastPacket = now;
            Monitor.Pulse(_gate);
        }
    }

    public int QueuedFrames
    {
        get
        {
            lock (_gate) return _queue.Sum(b => b.Length / 4);
        }
    }

    /// <summary>Frames queued before playing starts (and again after an underrun): the cushion for network jitter.</summary>
    // ---- tones (doorbell gong, smoke beeps): in place of the stream, or alone between streams ----

    /// <summary>Full scale, short of clipping: an alert is as loud as the panel gets, whatever volume and mute say.</summary>
    private const float ToneLevel = 0.9f;

    private readonly List<float> _tone = new();
    private int _tonePos;
    private DateTime _toneAt = DateTime.MinValue;

    /// <summary>A tone (hz &lt;= 1: a pause) after the ones still waiting, at full volume. The stream is silent meanwhile.</summary>
    public void Tone(float hz, int ms)
    {
        var n = Rate * ms / 1000;
        var fade = Rate * 5 / 1000;
        lock (_gate)
        {
            if (_tonePos > 0)
            {
                _tone.RemoveRange(0, _tonePos);
                _tonePos = 0;
            }
            for (var i = 0; i < n; i++)
            {
                var env = Math.Min(1f, Math.Min(i, n - 1 - i) / (float)fade);
                _tone.Add(hz <= 1 ? 0f : ToneLevel * env * MathF.Sin(2 * MathF.PI * hz * i / Rate));
            }
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>Drops the tones still waiting (the alert was answered or silenced).</summary>
    public void StopTones()
    {
        lock (_gate)
        {
            _tone.Clear();
            _tonePos = 0;
        }
    }

    private bool TonePendingLocked => _tonePos < _tone.Count;

    /// <summary>Puts the next tone samples in place of a block's sound (both channels).</summary>
    private void MixTone(byte[] work, int frames)
    {
        lock (_gate)
        {
            if (!TonePendingLocked) return;
            for (var i = 0; i < frames && _tonePos < _tone.Count; i++)
            {
                var t = (short)(_tone[_tonePos++] * 32767);
                BinaryPrimitives.WriteInt16LittleEndian(work.AsSpan(i * 4), t);
                BinaryPrimitives.WriteInt16LittleEndian(work.AsSpan(i * 4 + 2), t);
            }
            _toneAt = DateTime.UtcNow;
        }
    }

    private int PrefillFrames => Rate * CushionMs / 1000;

    /// <summary>Below this much in the device, an empty queue is a real underrun; above it the writer waits.</summary>
    private const int DeviceLowFrames = Rate * 8 / 1000;

    /// <summary>
    ///     The writer. Packets arrive every 7.5 ms with jitter; the device drains at its own clock. An empty
    ///     queue is normal for a moment (the next packet is on its way): the writer waits while the device
    ///     still has sound. Only when the device runs low does it count an underrun and build up the cushion
    ///     again. Between streams it writes silence for a few seconds, then closes the device.
    /// </summary>
    private void Run()
    {
        IntPtr pcm = IntPtr.Zero;
        var silence = new byte[Frames * 4];
        var work = new byte[(Frames + 1) * 4];
        var mono = new float[Frames];
        var noAlsa = false;
        var playing = false;
        var playingSince = DateTime.MinValue;
        while (!_stop)
        {
            try
            {
                if (_reopen && pcm != IntPtr.Zero)
                {
                    Alsa.snd_pcm_close(pcm);
                    pcm = IntPtr.Zero;
                    playing = false;
                }
                _reopen = false;

                byte[]? block = null;
                var toneOnly = false;
                var queued = 0;
                lock (_gate)
                {
                    queued = QueuedFramesLocked();
                    if (!playing && queued >= PrefillFrames)
                    {
                        // Start with the newest cushion only: what piled up while the device opened (or
                        // during a gap) is late already and would only add delay.
                        while (_queue.Count > 1 && QueuedFramesLocked() - _queue.Peek().Length / 4 >= PrefillFrames)
                            _queue.Dequeue();
                        playing = true;
                        playingSince = DateTime.UtcNow;
                    }
                    if (playing && _queue.Count > 0) block = _queue.Dequeue();
                    else if (!playing && TonePendingLocked)
                    {
                        block = new byte[Frames * 4];
                        toneOnly = true;
                    }
                    else if (pcm == IntPtr.Zero) Monitor.Wait(_gate, 100);
                }

                if (block == null)
                {
                    if (pcm == IntPtr.Zero) continue;
                    var delay = Delay(pcm);
                    if (playing)
                    {
                        // The next packet is late. Wait while the device still plays; only a device about to
                        // run dry is an underrun, and then the cushion is built up again first.
                        if (delay > DeviceLowFrames)
                        {
                            lock (_gate)
                                if (_queue.Count == 0) Monitor.Wait(_gate, 2);
                            continue;
                        }
                        // The first seconds after a start (device opening, the stream settling) do not count.
                        if (Live && DateTime.UtcNow - playingSince > TimeSpan.FromSeconds(3))
                        {
                            Underruns++;
                            GrowCushion();
                        }
                        playing = false;
                    }
                    // Not playing (a gap, or filling the cushion): silence keeps the clock running for a
                    // while, so the amplifier does not pop, then the device closes. Keep the device short of
                    // silence so new sound does not wait behind it.
                    if ((DateTime.UtcNow - LastPacket).TotalMilliseconds > SilenceKeepMs &&
                        (DateTime.UtcNow - _toneAt).TotalMilliseconds > 1500)
                    {
                        Alsa.snd_pcm_close(pcm);
                        pcm = IntPtr.Zero;
                        continue;
                    }
                    if (delay < DeviceLowFrames * 2) Write(pcm, silence, Frames);
                    else
                        lock (_gate)
                            if (_queue.Count == 0) Monitor.Wait(_gate, 2);
                    continue;
                }

                if (pcm == IntPtr.Zero && !noAlsa)
                {
                    pcm = Open(out var err);
                    if (pcm == IntPtr.Zero)
                    {
                        Error = err;
                        noAlsa = err.StartsWith("libasound", StringComparison.Ordinal);
                    }
                    else Error = null;
                }

                var frames = block.Length / 4;
                Buffer.BlockCopy(block, 0, work, 0, block.Length);
                if (toneOnly)
                {
                    MixTone(work, frames);
                    if (pcm == IntPtr.Zero) Thread.Sleep(TimeSpan.FromMilliseconds(frames * 1000.0 / Rate));
                    else Write(pcm, work, frames);
                    continue;
                }
                frames = Correct(pcm, work, frames);
                if (frames == 0) continue; // skipped: far behind
                ApplyGain(work, frames, mono);
                Tap?.Invoke(mono.AsSpan(0, Math.Min(frames, mono.Length)).ToArray());
                MixTone(work, frames);

                if (pcm == IntPtr.Zero)
                {
                    // No device: keep time so the queue does not grow, and stay quiet.
                    Thread.Sleep(TimeSpan.FromMilliseconds(frames * 1000.0 / Rate));
                    continue;
                }
                Write(pcm, work, frames);
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                playing = false;
                if (pcm != IntPtr.Zero)
                {
                    try { Alsa.snd_pcm_close(pcm); } catch { /* gone */ }
                    pcm = IntPtr.Zero;
                }
                Thread.Sleep(500);
            }
        }
        if (pcm != IntPtr.Zero) Alsa.snd_pcm_close(pcm);
    }

    private int QueuedFramesLocked()
    {
        var n = 0;
        foreach (var b in _queue) n += b.Length / 4;
        return n;
    }

    private static long Delay(IntPtr pcm) =>
        pcm != IntPtr.Zero && Alsa.snd_pcm_delay(pcm, out var d) == 0 ? Math.Max(0, d) : 0;

    /// <summary>
    ///     Holds queue plus device delay near the target: one frame dropped or repeated per block, with 15 ms
    ///     of room either way, so it only corrects the slow drift of two clocks and never the normal jitter.
    /// </summary>
    private int Correct(IntPtr pcm, byte[] work, int frames)
    {
        var total = Delay(pcm) + QueuedFrames;
        ShrinkCushion();
        var target = TargetMs * Rate / 1000;
        // Far too late (a burst after a stall): skip this packet altogether.
        if (total > target + Rate * 50 / 1000)
            return 0;
        if (total > target + Rate * 15 / 1000 && frames > 2)
            return frames - 1; // drop the last frame
        if (total < target - Rate * 15 / 1000 && frames < Frames + 1)
        {
            // repeat the last frame
            Buffer.BlockCopy(work, (frames - 1) * 4, work, frames * 4, 4);
            return frames + 1;
        }
        return frames;
    }

    /// <summary>Volume on a squared curve, like a fader; mute is silence. Fills the mono copy.</summary>
    private void ApplyGain(byte[] work, int frames, float[] mono)
    {
        var v = Muted ? 0f : Volume / 100f;
        var gain = v * v;
        for (var i = 0; i < frames; i++)
        {
            var l = BinaryPrimitives.ReadInt16LittleEndian(work.AsSpan(i * 4));
            var r = BinaryPrimitives.ReadInt16LittleEndian(work.AsSpan(i * 4 + 2));
            if (i < mono.Length) mono[i] = (l + r) / 65536f;
            BinaryPrimitives.WriteInt16LittleEndian(work.AsSpan(i * 4), (short)(l * gain));
            BinaryPrimitives.WriteInt16LittleEndian(work.AsSpan(i * 4 + 2), (short)(r * gain));
        }
    }

    /// <summary>
    ///     Opens the chosen device. ALSA's "default" can name a card that is not there (the reTerminal image's
    ///     asound.conf wants a microphone hat): then the first real card plays, an alarm must not stay silent.
    /// </summary>
    private IntPtr Open(out string error)
    {
        var chosen = string.IsNullOrWhiteSpace(_device) ? "" : _device;
        var name = chosen.Length > 0 ? chosen : _fallback ?? "default";
        var pcm = OpenDevice(name, out error);
        if (pcm != IntPtr.Zero || chosen.Length > 0 || error.StartsWith("libasound", StringComparison.Ordinal)) return pcm;
        _fallback = null;
        foreach (var (device, _) in Cards())
        {
            pcm = OpenDevice(device, out var why);
            if (pcm == IntPtr.Zero)
            {
                error += "; " + why;
                continue;
            }
            _fallback = device;
            error = "";
            return pcm;
        }
        return IntPtr.Zero;
    }

    private static IntPtr OpenDevice(string name, out string error)
    {
        error = "";
        try
        {
            var rc = Alsa.snd_pcm_open(out var pcm, name, 0, 0);
            if (rc < 0)
            {
                error = $"open {name}: {Alsa.Error(rc)}";
                return IntPtr.Zero;
            }
            // S16_LE, interleaved, 2 channels, 48 kHz, resampling allowed, about 40 ms in the device.
            rc = Alsa.snd_pcm_set_params(pcm, 2, 3, 2, Rate, 1, 40000);
            if (rc < 0)
            {
                Alsa.snd_pcm_close(pcm);
                error = $"set params {name}: {Alsa.Error(rc)}";
                return IntPtr.Zero;
            }
            return pcm;
        }
        catch (DllNotFoundException)
        {
            error = "libasound not available: no sound output";
            return IntPtr.Zero;
        }
        catch (EntryPointNotFoundException)
        {
            error = "libasound not usable: no sound output";
            return IntPtr.Zero;
        }
    }

    private void Write(IntPtr pcm, byte[] data, int frames)
    {
        var done = 0;
        while (done < frames && !_stop)
        {
            long n;
            unsafe
            {
                fixed (byte* p = &data[done * 4])
                    n = Alsa.snd_pcm_writei(pcm, p, (ulong)(frames - done));
            }
            if (n < 0)
            {
                if (n == -32) Underruns++; // EPIPE: the device ran dry
                if (Alsa.snd_pcm_recover(pcm, (int)n, 1) < 0)
                    throw new IOException("ALSA write: " + Alsa.Error((int)n));
                continue;
            }
            done += (int)n;
        }
    }

    public void Dispose()
    {
        _stop = true;
        lock (_gate) Monitor.PulseAll(_gate);
        _thread.Join(1000);
    }

    /// <summary>The sound cards ALSA knows, as (device, label): from /proc/asound/cards.</summary>
    public static IReadOnlyList<(string Device, string Label)> Cards()
    {
        var list = new List<(string, string)>();
        try
        {
            if (!File.Exists("/proc/asound/cards")) return list;
            foreach (var line in File.ReadAllLines("/proc/asound/cards"))
            {
                // " 0 [MAX98357A      ]: simple-card - MAX98357A"
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*(\d+)\s+\[(\w+)\s*\]:\s*(.*?)\s+-\s+(.*)$");
                if (!m.Success) continue;
                var id = m.Groups[2].Value;
                if (id.StartsWith("vc4hdmi", StringComparison.OrdinalIgnoreCase)) continue; // no screen with sound here
                list.Add(($"plughw:CARD={id},DEV=0", m.Groups[4].Value.Trim()));
            }
        }
        catch { /* none */ }
        return list;
    }

    private static unsafe class Alsa
    {
        private const string Lib = "libasound.so.2";

        [DllImport(Lib)] public static extern int snd_pcm_open(out IntPtr pcm, string name, int stream, int mode);
        [DllImport(Lib)] public static extern int snd_pcm_set_params(IntPtr pcm, int format, int access, uint channels,
            uint rate, int softResample, uint latencyUs);
        [DllImport(Lib)] public static extern long snd_pcm_writei(IntPtr pcm, byte* buffer, ulong frames);
        [DllImport(Lib)] public static extern int snd_pcm_recover(IntPtr pcm, int err, int silent);
        [DllImport(Lib)] public static extern int snd_pcm_delay(IntPtr pcm, out long delay);
        [DllImport(Lib)] public static extern int snd_pcm_close(IntPtr pcm);
        [DllImport(Lib)] private static extern IntPtr snd_strerror(int err);

        public static string Error(int err)
        {
            try { return Marshal.PtrToStringAnsi(snd_strerror(err)) ?? err.ToString(); }
            catch { return err.ToString(); }
        }
    }
}
