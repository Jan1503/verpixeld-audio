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
