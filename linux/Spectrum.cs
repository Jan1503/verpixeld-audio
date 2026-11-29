namespace VerpixeldAudio;

/// <summary>
///     28 bands from what is played, for the wall visualizer (VSPC to the host) and the screensaver:
///     a 1024-point FFT about 30 times a second, bands spaced logarithmically from 40 Hz to 16 kHz,
///     levels 0–255 on a 60 dB scale, rising at once and falling slowly.
/// </summary>
public sealed class Spectrum
{
    public const int Bands = 28;
    private const int N = 1024;
    private const int Rate = 48000;
    private const int Hop = Rate / 30;

    private readonly float[] _ring = new float[N];
    private int _pos;
    private int _sinceLast;
    private readonly float[] _window = new float[N];
    private readonly float[] _re = new float[N];
    private readonly float[] _im = new float[N];
    private readonly (int Lo, int Hi)[] _bins = new (int, int)[Bands];
    private readonly float[] _level = new float[Bands];
    private readonly object _gate = new();

    public byte[] Levels { get; } = new byte[Bands];
    public byte Sequence { get; private set; }

    /// <summary>Raised after each new set of levels (on the audio thread).</summary>
    public event Action? Updated;

    public Spectrum()
    {
        for (var i = 0; i < N; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (N - 1));
        double lo = 40, hi = 16000;
        for (var b = 0; b < Bands; b++)
        {
            var f0 = lo * Math.Pow(hi / lo, b / (double)Bands);
            var f1 = lo * Math.Pow(hi / lo, (b + 1) / (double)Bands);
            var k0 = Math.Max(1, (int)Math.Floor(f0 * N / Rate));
            var k1 = Math.Max(k0, (int)Math.Ceiling(f1 * N / Rate) - 1);
            _bins[b] = (k0, Math.Min(k1, N / 2 - 1));
        }
    }

    public void Feed(float[] mono)
    {
        foreach (var s in mono)
        {
            _ring[_pos] = s;
            _pos = (_pos + 1) % N;
            if (++_sinceLast < Hop) continue;
            _sinceLast = 0;
            Compute();
        }
    }

    /// <summary>Silence: let the bars fall.</summary>
    public void Decay()
    {
        lock (_gate)
        {
            for (var b = 0; b < Bands; b++)
            {
                _level[b] *= 0.8f;
                Levels[b] = (byte)Math.Clamp(_level[b], 0, 255);
            }
            Sequence++;
        }
        Updated?.Invoke();
    }

    private void Compute()
    {
        for (var i = 0; i < N; i++)
        {
            _re[i] = _ring[(_pos + i) % N] * _window[i];
            _im[i] = 0;
        }
        Fft(_re, _im);
        lock (_gate)
        {
            for (var b = 0; b < Bands; b++)
            {
                var (k0, k1) = _bins[b];
                float peak = 0;
                for (var k = k0; k <= k1; k++)
                    peak = MathF.Max(peak, _re[k] * _re[k] + _im[k] * _im[k]);
                // Amplitude relative to a full-scale sine (N/4 after the Hann window), in dB.
                var db = 10 * MathF.Log10(peak / (N * N / 16f) + 1e-12f);
                // Higher bands carry less energy in music; tilt them up a little.
                db += 3f * b / Bands * 2;
                var v = Math.Clamp((db + 60f) / 60f * 255f, 0f, 255f);
                _level[b] = v > _level[b] ? v : _level[b] * 0.85f + v * 0.15f;
                Levels[b] = (byte)_level[b];
            }
            Sequence++;
        }
        Updated?.Invoke();
    }

    public byte[] Snapshot()
    {
        lock (_gate) return (byte[])Levels.Clone();
    }

    private static void Fft(float[] re, float[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * Math.PI / len;
            var wr = (float)Math.Cos(ang);
            var wi = (float)Math.Sin(ang);
            for (var i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var ur = re[i + k];
                    var ui = im[i + k];
                    var vr = re[i + k + len / 2] * cr - im[i + k + len / 2] * ci;
                    var vi = re[i + k + len / 2] * ci + im[i + k + len / 2] * cr;
                    re[i + k] = ur + vr;
                    im[i + k] = ui + vi;
                    re[i + k + len / 2] = ur - vr;
                    im[i + k + len / 2] = ui - vi;
                    var t = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = t;
                }
            }
        }
    }
}
