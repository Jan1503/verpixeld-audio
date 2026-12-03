using System.Diagnostics;
using System.Text.Json.Nodes;

namespace VerpixeldAudio;

/// <summary>
///     Wi-Fi through NetworkManager (<c>nmcli</c>): state, scan, connect, forget, radio on/off. The service user
///     needs the polkit rule from setup.sh. Passwords go to nmcli as an argument and are never logged.
/// </summary>
public sealed class WifiService
{
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WifiService(ILogger log) => _log = log;

    public static bool Available => OperatingSystem.IsLinux() && File.Exists("/usr/bin/nmcli");

    public string? LastError { get; private set; }

    /// <summary>What the band guard did last, for the MORE page and the log.</summary>
    public string? BandNote { get; private set; }

    public enum BandMove { Stay, To24, BackToAuto }

    /// <summary>
    ///     One look at the networks of the connected SSID. NetworkManager keeps the band it once chose, even
    ///     when 5 GHz hardly reaches the panel and 2.4 GHz of the same router is strong (the reTerminal in its
    ///     case: 5 GHz 42 %, 2.4 GHz 65 %, 112 ms ping). Weak 5 GHz with a clearly better 2.4 GHz: pin the
    ///     connection to 2.4 GHz. Pinned and the 5 GHz network strong again: back to automatic.
    /// </summary>
    internal static BandMove Decide(bool on5, int signal, int best24, int best5, bool pinnedTo24)
    {
        if (!pinnedTo24 && on5 && signal < 50 && best24 >= signal + 15) return BandMove.To24;
        if (pinnedTo24 && best5 >= 70) return BandMove.BackToAuto;
        return BandMove.Stay;
    }

    /// <summary>Checks the band once a minute (see <see cref="Decide" />); one change at most every 10 minutes.</summary>
    public async Task BandGuardAsync(CancellationToken ct)
    {
        if (!Available) return;
        var lastMove = DateTime.MinValue;
        var strong5 = 0;
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
            catch (OperationCanceledException) { return; }
            try { await CableGuardAsync(); }
            catch (Exception ex) { _log.LogDebug("cable guard: {Message}", ex.Message); }
            if (++tick % 6 != 0) continue;   // the band once a minute
            try
            {
                string? connection = null;
                foreach (var line in Lines((await RunAsync("-t", "-f", "DEVICE,TYPE,STATE,CONNECTION", "dev")).Out))
                {
                    var f = SplitTerse(line);
                    if (f.Count >= 4 && f[1] == "wifi" && f[2] == "connected") connection = f[3];
                }
                if (string.IsNullOrEmpty(connection)) continue;
                string? ssid = null;
                int freq = 0, signal = 0, best24 = 0, best5 = 0;
                var rows = Lines((await RunAsync("-t", "-f", "IN-USE,SSID,FREQ,SIGNAL", "dev", "wifi", "list", "--rescan", "auto")).Out)
                    .Select(SplitTerse).Where(f => f.Count >= 4).ToList();
                foreach (var f in rows.Where(f => f[0] == "*"))
                {
                    ssid = f[1];
                    freq = Mhz(f[2]);
                    int.TryParse(f[3], out signal);
                }
                if (ssid == null) continue;
                foreach (var f in rows.Where(f => f[1] == ssid))
                {
                    int.TryParse(f[3], out var s);
                    if (Mhz(f[2]) < 3000) best24 = Math.Max(best24, s);
                    else best5 = Math.Max(best5, s);
                }
                var band = (await RunAsync("-g", "802-11-wireless.band", "con", "show", connection)).Out.Trim();
                var pinned = band == "bg";
                strong5 = pinned && best5 >= 70 ? strong5 + 1 : 0;
                var move = Decide(freq >= 3000, signal, best24, best5, pinned);
                // Back to 5 GHz only after three strong looks in a row; never twice within 10 minutes.
                if (move == BandMove.BackToAuto && strong5 < 3) move = BandMove.Stay;
                if (move == BandMove.Stay || DateTime.UtcNow - lastMove < TimeSpan.FromMinutes(10)) continue;
                lastMove = DateTime.UtcNow;
                var to = move == BandMove.To24 ? "bg" : "";
                BandNote = move == BandMove.To24
                    ? $"5 GHz weak ({signal} %), 2.4 GHz {best24} %: switched to 2.4 GHz"
                    : $"5 GHz strong again ({best5} %): band back to automatic";
                _log.LogInformation("Wi-Fi band: {Note}", BandNote);
                await RunAsync("con", "modify", connection, "802-11-wireless.band", to);
                await RunAsync("--wait", "30", "con", "up", connection);
            }
            catch (Exception ex)
            {
                _log.LogDebug("band guard: {Message}", ex.Message);
            }
        }
    }

    // Switched off on the panel's own page (MORE -> Wi-Fi): then the cable guard leaves it off.
    private bool _userRadioOff;

    /// <summary>
    ///     With the LAN cable in, the Wi-Fi radio goes off; without it, back on (unless it was switched off on
    ///     the panel's page). A weak Wi-Fi link that is not even used still sends: slow, with retries, and it
    ///     takes air time from everything else on that access point (measured 01.12.: the ESP32 speaker on the
    ///     same access point lost over 1000 packets a minute, 120 in 3 minutes once the reTerminal's radio was off).
    /// </summary>
    private async Task CableGuardAsync()
    {
        var carrier = File.Exists("/sys/class/net/eth0/carrier") &&
                      (await File.ReadAllTextAsync("/sys/class/net/eth0/carrier")).Trim() == "1";
        var radioOn = (await RunAsync("radio", "wifi")).Out.Trim() == "enabled";
        if (carrier && radioOn)
        {
            await RunAsync("radio", "wifi", "off");
            BandNote = "LAN cable in: Wi-Fi off";
            _log.LogInformation("Wi-Fi: {Note}", BandNote);
        }
        else if (!carrier && !radioOn && !_userRadioOff)
        {
            // No cable and no Wi-Fi would leave the panel without a network.
            await RunAsync("radio", "wifi", "on");
            BandNote = "LAN cable out: Wi-Fi on";
            _log.LogInformation("Wi-Fi: {Note}", BandNote);
        }
    }

    private static int Mhz(string s) => int.TryParse(s.Split(' ')[0], out var v) ? v : 0;

    public async Task<JsonObject> StatusAsync()
    {
        var o = new JsonObject { ["available"] = Available };
        if (!Available) return o;
        var radio = (await RunAsync("radio", "wifi")).Out.Trim();
        o["radio"] = radio == "enabled";
        string? connection = null, state = null;
        foreach (var line in Lines((await RunAsync("-t", "-f", "DEVICE,TYPE,STATE,CONNECTION", "dev")).Out))
        {
            var f = SplitTerse(line);
            if (f.Count >= 4 && f[1] == "wifi")
            {
                state = f[2];
                connection = string.IsNullOrEmpty(f[3]) ? null : f[3];
                break;
            }
        }
        o["state"] = state;
        o["connection"] = connection;
        o["ip"] = WlanIp();
        o["error"] = LastError;
        o["band"] = BandNote;
        return o;
    }

    public async Task<JsonArray> ScanAsync()
    {
        var list = new JsonArray();
        if (!Available) return list;
        var r = await RunAsync("-t", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "dev", "wifi", "list", "--rescan", "yes");
        var seen = new HashSet<string>();
        foreach (var line in Lines(r.Out))
        {
            var f = SplitTerse(line);
            if (f.Count < 4 || string.IsNullOrWhiteSpace(f[1]) || !seen.Add(f[1])) continue;
            list.Add(new JsonObject
            {
                ["ssid"] = f[1],
                ["inUse"] = f[0] == "*",
                ["signal"] = int.TryParse(f[2], out var s) ? s : 0,
                ["secure"] = !string.IsNullOrWhiteSpace(f[3]) && f[3] != "--",
                ["known"] = false
            });
        }
        // Networks with a saved profile connect without a password.
        var known = Lines((await RunAsync("-t", "-f", "NAME,TYPE", "con", "show")).Out)
            .Select(SplitTerse).Where(f => f.Count >= 2 && f[1].Contains("wireless")).Select(f => f[0]).ToHashSet();
        foreach (var n in list.OfType<JsonObject>())
            n["known"] = known.Contains((string)n["ssid"]!);
        return list;
    }

    public async Task<(bool Ok, string Message)> ConnectAsync(string ssid, string? password)
    {
        if (!Available) return (false, "no NetworkManager here");
        if (string.IsNullOrWhiteSpace(ssid)) return (false, "no network");
        var args = new List<string> { "--wait", "30", "dev", "wifi", "connect", ssid };
        if (!string.IsNullOrEmpty(password)) { args.Add("password"); args.Add(password); }
        args.AddRange(["ifname", "wlan0"]);
        var r = await RunAsync(args.ToArray());
        var ok = r.Code == 0;
        LastError = ok ? null : Short(r.Err + r.Out);
        _log.LogInformation("Wi-Fi connect to {Ssid}: {Result}", ssid, ok ? "ok" : LastError);
        return (ok, ok ? "connected" : LastError ?? "failed");
    }

    public async Task<(bool Ok, string Message)> ForgetAsync(string ssid)
    {
        if (!Available) return (false, "no NetworkManager here");
        var r = await RunAsync("con", "delete", "id", ssid);
        _log.LogInformation("Wi-Fi forget {Ssid}: {Code}", ssid, r.Code);
        return (r.Code == 0, r.Code == 0 ? "forgotten" : Short(r.Err + r.Out));
    }

    public async Task<bool> RadioAsync(bool on)
    {
        if (!Available) return false;
        _userRadioOff = !on;
        var r = await RunAsync("radio", "wifi", on ? "on" : "off");
        _log.LogInformation("Wi-Fi radio {State}: {Code}", on ? "on" : "off", r.Code);
        return r.Code == 0;
    }

    private async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        await _gate.WaitAsync();
        try
        {
            var psi = new ProcessStartInfo("nmcli")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = p.StandardError.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return (p.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>nmcli -t output: fields split by ':', with '\:' and '\\' escaped.</summary>
    internal static List<string> SplitTerse(string line)
    {
        var fields = new List<string>();
        var cur = new System.Text.StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length) { cur.Append(line[++i]); continue; }
            if (c == ':') { fields.Add(cur.ToString()); cur.Clear(); continue; }
            cur.Append(c);
        }
        fields.Add(cur.ToString());
        return fields;
    }

    private static string? WlanIp()
    {
        try
        {
            var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.Name == "wlan0");
            return nic?.GetIPProperties().UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                ?.Address.ToString();
        }
        catch { return null; }
    }

    private static string Short(string s)
    {
        s = s.Replace("Error: ", "").Trim();
        var nl = s.IndexOf('\n');
        if (nl > 0) s = s[..nl];
        return s.Length > 120 ? s[..120] : s;
    }
}
