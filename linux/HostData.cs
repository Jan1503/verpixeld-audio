using System.Buffers.Binary;
using System.Text;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     What verpixeld has told the panel: play state, settings, lists, title, clock, cover and the wall
///     picture. Fed with the control datagrams (<see cref="Apply" />); every change bumps
///     <see cref="Version" /> so the UI can be told. Thread-safe.
/// </summary>
public sealed class HostData
{
    private readonly object _gate = new();

    public long Version { get; private set; }
    public event Action? Changed;
    public event Action? CoverChanged;
    public event Action? PictureChanged;
    public event Action? JpegChanged;

    // VPLY
    public PlayState State { get; private set; }
    public PlayFlags PlayFlags { get; private set; }
    public uint PositionMs { get; private set; }
    public uint DurationMs { get; private set; }
    public DateTime PlayAt { get; private set; } = DateTime.MinValue;

    // VSET
    public PanelFlags Flags { get; private set; }
    public int WallBrightness { get; private set; }
    public int SleepMinutes { get; private set; }
    public int SyncMs { get; private set; }
    public int AlarmMinute { get; private set; } = -1;
    public int AlarmDays { get; private set; }

    /// <summary>The panel's share of the wall brightness 1–100, or -1 when the panel's own slider rules.</summary>
    public int PanelBrightness { get; private set; } = -1;

    public DateTime SettingsAt { get; private set; } = DateTime.MinValue;

    // VTIT, VCLK, VFIT, VAPI
    public string Title { get; private set; } = "";

    /// <summary>The address of verpixeld's web UI ('VAPI'), for its API; null until verpixeld sends it.</summary>
    public string? HostUrl { get; private set; }
    public (int H, int M, int S)? Clock { get; private set; }
    public DateTime ClockAt { get; private set; }
    public bool Fill { get; private set; }

    // VALR: the doorbell (kind 1) or a smoke alarm (2), resent about once a second while it lasts
    public uint AlertId { get; private set; }
    public int AlertKind { get; private set; }
    public int AlertFlags { get; private set; }
    public string AlertText { get; private set; } = "";
    public DateTime AlertAt { get; private set; } = DateTime.MinValue;

    /// <summary>The alert that holds now: none when verpixeld has not sent VALR for 15 s (it is gone, the alert with it).</summary>
    public int AlertNow => DateTime.UtcNow - AlertAt < TimeSpan.FromSeconds(15) ? AlertKind : 0;

    /// <summary>The list pages (1 favorites, 2 radio, 3 layouts).</summary>
    private readonly PanelListData[] _lists = [new(1), new(2), new(3)];

    public sealed class PanelListData(int id)
    {
        public int Id { get; } = id;
        public byte Generation { get; internal set; }
        public int Active { get; internal set; } = -1;

        /// <summary>The default entry (the layout verpixeld starts with), -1 none: VLST byte 10.</summary>
        public int Default { get; internal set; } = -1;
        public string?[] Names { get; internal set; } = [];

        /// <summary>The same entries from 'VLSX' (up to 95 bytes each), when verpixeld sends them.</summary>
        public string?[] LongNames { get; internal set; } = [];

        /// <summary>The names, long ones when they are all there for this generation, else the short ones.</summary>
        public string[] Complete =>
            LongNames.Length == Names.Length && LongNames.Length > 0 && LongNames.All(n => n != null)
                ? LongNames.Select(n => n!).ToArray()
                : Names.All(n => n != null) ? Names.Select(n => n!).ToArray() : [];
    }

    public PanelListData List(int id)
    {
        lock (_gate) return _lists[Math.Clamp(id, 1, 3) - 1];
    }

    // VCOV: 80×80 RGB565, big-endian as the host packs it
    private readonly byte[] _coverBuild = new byte[PixToneProtocol.CoverSize * PixToneProtocol.CoverSize * 2];
    private readonly HashSet<int> _coverGot = [];
    private int _coverCount;

    public byte[]? Cover { get; private set; }
    public int CoverGeneration { get; private set; }

    // VPIC
    private int _picFrame = -1;
    private readonly HashSet<int> _picGot = [];
    private byte[] _picBuild = [];

    public Picture? LastPicture { get; private set; }

    /// <summary>Complete wall pictures so far (for the frame rate in /status).</summary>
    public long PictureCount { get; private set; }
    public DateTime PictureAt { get; private set; } = DateTime.MinValue;

    /// <summary>A wall picture: <see cref="Rows" /> rows from <see cref="OriginY" /> of a Width×Height frame.</summary>
    public sealed record Picture(int Width, int Height, int OriginY, int Rows, byte[] Rgb565, int Serial);

    // VJPG: the wall in its real size as JPEG
    private int _jpgFrame = -1;
    private readonly HashSet<int> _jpgGot = [];
    private byte[] _jpgBuild = [];

    /// <summary>A wall picture as a JPEG file (Width×Height), for the page to decode.</summary>
    public sealed record JpegPicture(int Width, int Height, byte[] Data, int Serial);

    public JpegPicture? LastJpeg { get; private set; }

    /// <summary>Volume from a VVOL, for the board to apply in RAM.</summary>
    public event Action<int, bool>? VolumeRequested;

    /// <summary>Takes one control datagram. Returns false for anything that is not one.</summary>
    public bool Apply(ReadOnlySpan<byte> d)
    {
        if (d.Length < 5) return false;
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(d);
        switch (magic)
        {
            case PixToneProtocol.MagicPlay when d.Length >= 16:
                lock (_gate)
                {
                    var state = (PlayState)d[4];
                    var flags = (PlayFlags)d[5];
                    var pos = BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);
                    var dur = BinaryPrimitives.ReadUInt32LittleEndian(d[12..]);
                    var changed = state != State || flags != PlayFlags || dur != DurationMs ||
                                  Math.Abs((long)pos - ExpectedPositionLocked()) > 1500;
                    State = state;
                    PlayFlags = flags;
                    PositionMs = pos;
                    DurationMs = dur;
                    PlayAt = DateTime.UtcNow;
                    if (changed) Bump();
                }
                return true;

            case PixToneProtocol.MagicAlert when d.Length >= 10:
                lock (_gate)
                {
                    var id = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
                    var kind = d[8] <= 2 ? d[8] : 0;
                    int flags = d[9];
                    var text = Encoding.UTF8.GetString(d[10..]);
                    var wasOn = AlertNow != 0;
                    AlertAt = DateTime.UtcNow;
                    if (id != AlertId || kind != AlertKind || flags != AlertFlags || text != AlertText || wasOn != (kind != 0))
                    {
                        AlertId = id;
                        AlertKind = kind;
                        AlertFlags = flags;
                        AlertText = text;
                        Bump();
                    }
                }
                return true;

            case PixToneProtocol.MagicSettings when d.Length >= 10:
                lock (_gate)
                {
                    var flags = (PanelFlags)d[4];
                    var bright = d[5];
                    var sleep = BinaryPrimitives.ReadUInt16LittleEndian(d[6..]);
                    var sync = BinaryPrimitives.ReadInt16LittleEndian(d[8..]);
                    var alarm = d.Length >= 12 ? BinaryPrimitives.ReadUInt16LittleEndian(d[10..]) : (ushort)0xFFFF;
                    var days = d.Length >= 13 ? d[12] & 0x7F : 0;
                    var panel = d.Length >= 14 && d[13] != 0xFF ? Math.Clamp((int)d[13], 1, 100) : -1;
                    var alarmMinute = alarm < 1440 ? alarm : -1;
                    var changed = flags != Flags || bright != WallBrightness || sleep != SleepMinutes ||
                                  sync != SyncMs || alarmMinute != AlarmMinute || days != AlarmDays ||
                                  panel != PanelBrightness;
                    Flags = flags;
                    WallBrightness = bright;
                    SleepMinutes = sleep;
                    SyncMs = sync;
                    AlarmMinute = alarmMinute;
                    AlarmDays = days;
                    PanelBrightness = panel;
                    SettingsAt = DateTime.UtcNow;
                    if (changed) Bump();
                }
                return true;

            case PixToneProtocol.MagicList when d.Length >= 12:
                ApplyList(d, false);
                return true;

            case PixToneProtocol.MagicListLong when d.Length >= 12:
                ApplyList(d, true);
                return true;

            case PixToneProtocol.MagicTitle:
                {
                    var title = Encoding.UTF8.GetString(d[4..]).TrimEnd('\0').Trim();
                    lock (_gate)
                    {
                        if (title == Title) return true;
                        Title = title;
                        Bump();
                    }
                    return true;
                }

            case PixToneProtocol.MagicClock when d.Length >= 7:
                lock (_gate)
                {
                    Clock = (d[4], d[5], d[6]);
                    ClockAt = DateTime.UtcNow;
                }
                return true;

            case PixToneProtocol.MagicFill:
                lock (_gate)
                {
                    var on = d[4] != 0;
                    if (on == Fill) return true;
                    Fill = on;
                    Bump();
                }
                return true;

            case PixToneProtocol.MagicApi:
                {
                    var url = Encoding.UTF8.GetString(d[4..]).Trim();
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
                        return true;
                    lock (_gate)
                    {
                        if (url == HostUrl) return true;
                        HostUrl = url;
                        Bump();
                    }
                    return true;
                }

            case PixToneProtocol.MagicVolume when d.Length >= 6:
                VolumeRequested?.Invoke(Math.Clamp((int)d[4], 0, 100), d[5] != 0);
                return true;

            case PixToneProtocol.MagicCover when d.Length >= 8:
                ApplyCover(d);
                return true;

            case PixToneProtocol.MagicPicture when d.Length >= 16:
                ApplyPicture(d);
                return true;

            case PixToneProtocol.MagicJpeg when d.Length > PixToneProtocol.JpegHeaderBytes:
                ApplyJpeg(d);
                return true;
        }
        return false;
    }

    /// <summary>Where playback should be now, counting on from the last VPLY.</summary>
    public uint ExpectedPositionMs()
    {
        lock (_gate) return (uint)ExpectedPositionLocked();
    }

    private long ExpectedPositionLocked()
    {
        if (State != PlayState.Playing || PlayAt == DateTime.MinValue) return PositionMs;
        var pos = PositionMs + (long)(DateTime.UtcNow - PlayAt).TotalMilliseconds;
        return DurationMs > 0 ? Math.Min(pos, DurationMs) : pos;
    }

    /// <summary>The host's local time, counting on from the last VCLK; null before the first.</summary>
    public DateTime? HostTime()
    {
        lock (_gate)
        {
            if (Clock is not { } c) return null;
            var t = DateTime.Today.AddHours(c.H).AddMinutes(c.M).AddSeconds(c.S);
            return t + (DateTime.UtcNow - ClockAt);
        }
    }

    private void ApplyList(ReadOnlySpan<byte> d, bool isLong)
    {
        int id = d[4];
        if (id is < 1 or > 3) return;
        var gen = d[5];
        int total = d[6], first = d[7], count = d[8];
        var active = d[9] == 0xFF ? -1 : d[9];
        // Byte 10 was padding before; only the layouts list carries a default.
        var def = id == 3 && d[10] < total ? d[10] : -1;
        if (total > PixToneProtocol.ListMax || first + count > total) return;
        var nameBytes = isLong ? PixToneProtocol.ListLongNameBytes : PixToneProtocol.ListNameBytes;
        lock (_gate)
        {
            var list = _lists[id - 1];
            var changed = false;
            // A new generation (or size) starts both name sets over.
            if (list.Generation != gen || list.Names.Length != total)
            {
                list.Generation = gen;
                list.Names = new string?[total];
                list.LongNames = [];
                changed = true;
            }
            if (isLong && list.LongNames.Length != total) list.LongNames = new string?[total];
            var names = isLong ? list.LongNames : list.Names;
            for (var i = 0; i < count; i++)
            {
                var at = 12 + i * nameBytes;
                if (at + nameBytes > d.Length) break;
                var raw = d.Slice(at, nameBytes);
                var end = raw.IndexOf((byte)0);
                var name = Encoding.UTF8.GetString(end < 0 ? raw : raw[..end]);
                if (names[first + i] != name)
                {
                    names[first + i] = name;
                    changed = true;
                }
            }
            if (list.Active != active || list.Default != def)
            {
                list.Active = active;
                list.Default = def;
                changed = true;
            }
            if (changed) Bump();
        }
    }

    private void ApplyCover(ReadOnlySpan<byte> d)
    {
        int index = d[4], count = d[5];
        var fire = false;
        lock (_gate)
        {
            if (count == 0)
            {
                _coverGot.Clear();
                _coverCount = 0;
                if (Cover == null) return;
                Cover = null;
                CoverGeneration++;
                fire = true;
            }
            else
            {
                if (count != _coverCount || index == 0 && _coverGot.Count == count)
                {
                    _coverGot.Clear();
                    _coverCount = count;
                }
                var data = d[8..];
                var off = index * PixToneProtocol.PictureChunkBytes;
                if (off >= _coverBuild.Length) return;
                var n = Math.Min(data.Length, _coverBuild.Length - off);
                data[..n].CopyTo(_coverBuild.AsSpan(off));
                _coverGot.Add(index);
                if (_coverGot.Count == count)
                {
                    var cover = (byte[])_coverBuild.Clone();
                    if (Cover == null || !cover.AsSpan().SequenceEqual(Cover))
                    {
                        Cover = cover;
                        CoverGeneration++;
                        fire = true;
                    }
                }
            }
        }
        if (fire) CoverChanged?.Invoke();
    }

    private void ApplyPicture(ReadOnlySpan<byte> d)
    {
        int frame = d[4], index = d[5], count = d[6], originY = d[7], rows = d[8];
        var stride = BinaryPrimitives.ReadUInt16LittleEndian(d[9..]);
        var width = BinaryPrimitives.ReadUInt16LittleEndian(d[12..]);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(d[14..]);
        if (count == 0 || width is < 2 or > 1280 || height is < 1 or > 720 || rows < 1 ||
            originY + rows > height || stride == 0)
            return;
        var packed = rows * width * 2;
        Picture? done = null;
        lock (_gate)
        {
            if (frame != _picFrame || _picBuild.Length != packed)
            {
                _picFrame = frame;
                _picGot.Clear();
                if (_picBuild.Length != packed) _picBuild = new byte[packed];
            }
            var off = index * stride;
            if (off >= packed) return;
            var data = d[16..];
            var n = Math.Min(data.Length, packed - off);
            data[..n].CopyTo(_picBuild.AsSpan(off));
            _picGot.Add(index);
            if (_picGot.Count < count) return;
            done = new Picture(width, height, originY, rows, (byte[])_picBuild.Clone(), (LastPicture?.Serial ?? 0) + 1);
            LastPicture = done;
            PictureAt = DateTime.UtcNow;
            PictureCount++;
            _picFrame = -1;
            _picGot.Clear();
        }
        PictureChanged?.Invoke();
    }

    private void ApplyJpeg(ReadOnlySpan<byte> d)
    {
        int frame = d[4], index = d[5], count = d[6];
        var width = BinaryPrimitives.ReadUInt16LittleEndian(d[8..]);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(d[10..]);
        var total = (int)BinaryPrimitives.ReadUInt32LittleEndian(d[12..]);
        if (count == 0 || total is <= 0 or > 4 << 20 || width is < 1 or > 4096 || height is < 1 or > 4096) return;
        lock (_gate)
        {
            if (frame != _jpgFrame || _jpgBuild.Length != total)
            {
                _jpgFrame = frame;
                _jpgGot.Clear();
                _jpgBuild = new byte[total];
            }
            var off = index * PixToneProtocol.JpegChunkBytes;
            var data = d[PixToneProtocol.JpegHeaderBytes..];
            if (off >= total) return;
            var n = Math.Min(data.Length, total - off);
            data[..n].CopyTo(_jpgBuild.AsSpan(off));
            _jpgGot.Add(index);
            if (_jpgGot.Count < count) return;
            LastJpeg = new JpegPicture(width, height, _jpgBuild, (LastJpeg?.Serial ?? 0) + 1);
            PictureAt = DateTime.UtcNow;
            PictureCount++;
            _jpgFrame = -1;
            _jpgGot.Clear();
            _jpgBuild = [];
        }
        JpegChanged?.Invoke();
    }

    private void Bump()
    {
        Version++;
        // Raised under the lock's caller; listeners only flag work for later.
        Changed?.Invoke();
    }
}
