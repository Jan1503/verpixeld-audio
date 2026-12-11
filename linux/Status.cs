using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json.Nodes;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     <c>GET /status</c> in the RP2350 boards' shape, so verpixeld finds and polls this board like the others.
/// </summary>
public static class Status
{
    public static string Version { get; } =
        "linux-" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0");

    public static string Name(Board board) =>
        string.IsNullOrWhiteSpace(board.Settings.Name) ? Environment.MachineName : board.Settings.Name;

    public static JsonObject Json(Board board)
    {
        var a = board.Audio;
        var json = new JsonObject
        {
            ["kind"] = AudioAnnouncement.KindValue,
            ["board"] = "linux",
            ["ip"] = LocalIp(),
            ["host"] = Name(board),
            ["ver"] = Version,
            ["udp"] = board.UdpPort,
            ["web"] = PixToneProtocol.WebPort,
            ["pic"] = board.PicPort,
            // The wall picture as JPEG in its real size (VJPG), instead of 480-wide RGB565.
            ["jpg"] = 1,
            ["jpgBytes"] = board.Host.LastJpeg?.Data.Length ?? 0,
            ["vol"] = a.Volume,
            ["mute"] = a.Muted ? 1 : 0,
            ["live"] = a.Live ? 1 : 0,
            ["fill"] = a.QueuedFrames,
            ["lat"] = a.TargetMs,
            ["underrun"] = a.Underruns,
            ["overrun"] = a.Overruns,
            ["packets"] = a.Packets,
            ["jumps"] = a.Jumps,
            ["maxGap"] = a.MaxGapMs,
            ["senders"] = board.PcmSourceChanges,
            ["up"] = (long)(DateTime.UtcNow - board.Started).TotalSeconds,
            ["title"] = board.Host.Title,
            ["out"] = string.IsNullOrEmpty(a.Device) ? a.Fallback ?? "default" : a.Device,
            ["audioError"] = a.Error,
            ["peer"] = board.HostAddress,
            ["pics"] = board.Host.PictureCount,
            ["cover"] = board.Host.Cover != null ? 1 : 0,
            ["ui"] = board.UiClients
        };
        // How it is connected, for verpixeld's panel list: the Wi-Fi signal or the cable.
        var (ip, nic) = LocalAddress();
        if (nic != null && WifiSignal(nic) is { } dbm)
        {
            json["wifi"] = ip;
            json["rssi"] = dbm;
        }
        else if (nic != null) json["lan"] = ip;
        return json;
    }

    /// <summary>The signal of a Wi-Fi interface in dBm from /proc/net/wireless; null for a cable.</summary>
    private static int? WifiSignal(string nic)
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/net/wireless").Skip(2))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 4 || f[0].TrimEnd(':') != nic) continue;
                return double.TryParse(f[3].TrimEnd('.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var level) ? (int)level : null;
            }
        }
        catch { /* not Linux */ }
        return null;
    }

    /// <summary>The first IPv4 address of an interface that is up (not loopback).</summary>
    public static string LocalIp() => LocalAddress().Ip;

    private static (string Ip, string? Nic) LocalAddress()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                         .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                     n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                     // Docker's bridge and its links are no address verpixeld can reach.
                                     !n.Name.StartsWith("docker") && !n.Name.StartsWith("veth") &&
                                     !n.Name.StartsWith("br-"))
                         .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1))
            {
                var ip = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ip != null) return (ip.Address.ToString(), nic.Name);
            }
        }
        catch { /* none */ }
        return ("127.0.0.1", null);
    }
}
