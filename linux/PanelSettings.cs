using System.Text.Json;

namespace VerpixeldAudio;

/// <summary>
///     What the panel keeps across restarts, like the RP2350 boards keep it in flash. Stored as JSON next
///     to the binary or in the path given by <c>VPA_SETTINGS</c>.
/// </summary>
public sealed class PanelSettings
{
    public int Volume { get; set; } = 70;
    public bool Muted { get; set; }

    /// <summary>The panel's own screen brightness, 5–100 %.</summary>
    public int ScreenBrightness { get; set; } = 80;

    /// <summary>ALSA device for the sound, e.g. "plughw:CARD=MAX98357A,DEV=0"; empty: the first card.</summary>
    public string Output { get; set; } = "";

    /// <summary>Spectrum in the screensaver.</summary>
    public bool SaverSpectrum { get; set; } = true;

    /// <summary>Dim the screen with the room's light (light sensor).</summary>
    public bool AutoBrightness { get; set; }

    /// <summary>The share left in the dark with <see cref="AutoBrightness" />, 5–100 %.</summary>
    public int AutoMinimum { get; set; } = 20;

    /// <summary>Seconds without a touch before the screensaver; 0 never.</summary>
    public int SaverSeconds { get; set; } = 30;

    /// <summary>What the four keys do (F1, F2, F3, O): see <see cref="KeyActions" />.</summary>
    public string[] Keys { get; set; } = ["voldown", "volup", "playpause", "next"];

    public static readonly string[] KeyActions =
        ["none", "voldown", "volup", "mute", "playpause", "stop", "prev", "next", "saver", "wallpower"];

    /// <summary>verpixeld's web address by hand (e.g. "https://192.168.10.64:5006"); empty: what verpixeld sends.</summary>
    public string VerpixeldUrl { get; set; } = "";

    /// <summary>go2rtc for the camera page (e.g. "http://192.168.10.64:1984"); empty: verpixeld's host, port 1984.</summary>
    public string CamerasUrl { get; set; } = "";

    /// <summary>Weather for the screensaver: place name and coordinates (empty name: no weather).</summary>
    public string WeatherPlace { get; set; } = "";
    public double WeatherLat { get; set; }
    public double WeatherLon { get; set; }

    /// <summary>Screensaver: "auto" (wall picture, cover for music), "clock" (clock and weather), "wall".</summary>
    public string SaverMode { get; set; } = "auto";

    /// <summary>A label shown in verpixeld's board list; empty: the host name.</summary>
    public string Name { get; set; } = "";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("VPA_SETTINGS") is { Length: > 0 } p
            ? p
            : Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static PanelSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return (JsonSerializer.Deserialize<PanelSettings>(File.ReadAllText(path)) ?? new PanelSettings()).Clean();
        }
        catch
        {
            // A broken file must not keep the panel from starting; it is rewritten on the next change.
        }
        return new PanelSettings();
    }

    public void Save(string path)
    {
        lock (Gate)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, path, true);
        }
    }

    internal PanelSettings Clean()
    {
        Volume = Math.Clamp(Volume, 0, 100);
        ScreenBrightness = Math.Clamp(ScreenBrightness, 5, 100);
        SaverSeconds = Math.Clamp(SaverSeconds, 0, 3600);
        AutoMinimum = Math.Clamp(AutoMinimum, 5, 100);
        Output ??= "";
        Name ??= "";
        VerpixeldUrl = (VerpixeldUrl ?? "").Trim().TrimEnd('/');
        CamerasUrl = (CamerasUrl ?? "").Trim().TrimEnd('/');
        WeatherPlace ??= "";
        if (SaverMode is not ("auto" or "clock" or "wall")) SaverMode = "auto";
        var keys = (Keys ?? []).Take(4).Select(k => KeyActions.Contains(k) ? k : "none").ToList();
        while (keys.Count < 4) keys.Add("none");
        Keys = keys.ToArray();
        return this;
    }
}
