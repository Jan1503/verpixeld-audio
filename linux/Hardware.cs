using System.Buffers.Binary;

namespace VerpixeldAudio;

/// <summary>The screen's backlight (/sys/class/backlight). Absent on machines without one.</summary>
public sealed class Backlight
{
    private readonly string? _dir;
    private readonly int _max;
    private int _last = -1;

    public Backlight()
    {
        try
        {
            if (!Directory.Exists("/sys/class/backlight")) return;
            _dir = Directory.GetDirectories("/sys/class/backlight").OrderBy(d => d).FirstOrDefault();
            if (_dir != null) _max = int.Parse(File.ReadAllText(Path.Combine(_dir, "max_brightness")).Trim());
        }
        catch
        {
            _dir = null;
        }
    }

    public bool Present => _dir != null && _max > 0;
    public string? Error { get; private set; }

    /// <summary>Sets the backlight in percent (0 = off).</summary>
    public void Set(double percent)
    {
        if (!Present) return;
        var raw = (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * _max);
        if (percent > 0) raw = Math.Max(raw, 1);
        if (raw == _last) return;
        try
        {
            File.WriteAllText(Path.Combine(_dir!, "brightness"), raw.ToString());
            _last = raw;
            Error = null;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }
}

/// <summary>An ambient light sensor through IIO (the reTerminal's LTR-303), in lux; null when absent.</summary>
public sealed class LightSensor
{
    private readonly string? _file;

    public LightSensor()
    {
        try
        {
            if (!Directory.Exists("/sys/bus/iio/devices")) return;
            _file = Directory.GetDirectories("/sys/bus/iio/devices")
                .SelectMany(d => Directory.GetFiles(d, "in_illuminance*input"))
                .FirstOrDefault();
        }
        catch
        {
            _file = null;
        }
    }

    public bool Present => _file != null;

    public double? Lux
    {
        get
        {
            if (_file == null) return null;
            try { return double.Parse(File.ReadAllText(_file).Trim(), System.Globalization.CultureInfo.InvariantCulture); }
            catch { return null; }
        }
    }
}

/// <summary>
///     The device's own keys: an input device named <c>reterminal_keys</c> (the keys overlay gives F13–F16).
///     Raises the key number 0–3 on each press.
/// </summary>
public sealed class HardwareKeys
{
    private const string DeviceName = "reterminal_keys";
    private const int FirstCode = 183; // KEY_F13

    public event Action<int>? Pressed;
    public string? Device { get; private set; }
    public string? Error { get; private set; }

    public void Start(CancellationToken ct) => _ = Task.Run(() => Run(ct), ct);

    private async Task Run(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Device = Find();
            if (Device == null)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                await using var fs = new FileStream(Device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1,
                    FileOptions.None);
                // struct input_event on 64-bit Linux: timeval (16), type u16, code u16, value s32.
                var ev = new byte[24];
                while (!ct.IsCancellationRequested)
                {
                    var got = 0;
                    while (got < ev.Length)
                    {
                        var n = await fs.ReadAsync(ev.AsMemory(got), ct).ConfigureAwait(false);
                        if (n == 0) throw new EndOfStreamException();
                        got += n;
                    }
                    var type = BinaryPrimitives.ReadUInt16LittleEndian(ev.AsSpan(16));
                    var code = BinaryPrimitives.ReadUInt16LittleEndian(ev.AsSpan(18));
                    var value = BinaryPrimitives.ReadInt32LittleEndian(ev.AsSpan(20));
                    if (type == 1 && value == 1 && code is >= FirstCode and < FirstCode + 4)
                        Pressed?.Invoke(code - FirstCode);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Error = ex.Message;
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
    }

    private static string? Find()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories("/sys/class/input", "event*"))
            {
                var nameFile = Path.Combine(dir, "device", "name");
                if (File.Exists(nameFile) && File.ReadAllText(nameFile).Trim() == DeviceName)
                    return "/dev/input/" + Path.GetFileName(dir);
            }
        }
        catch { /* no input devices here */ }
        return null;
    }
}
