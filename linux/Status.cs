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
        return new JsonObject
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
            ["out"] = string.IsNullOrEmpty(a.Device) ? "default" : a.Device,
            ["audioError"] = a.Error,
            ["peer"] = board.HostAddress,
            ["pics"] = board.Host.PictureCount,
            ["cover"] = board.Host.Cover != null ? 1 : 0,
            ["ui"] = board.UiClients
        };
    }

    /// <summary>The first IPv4 address of an interface that is up (not loopback).</summary>
    public static string LocalIp()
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
                if (ip != null) return ip.Address.ToString();
            }
        }
        catch { /* none */ }
        return "127.0.0.1";
    }
}
