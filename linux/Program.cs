using PixTone;
using VerpixeldAudio;

// The verpixeld audio board on Linux. Environment:
//   VPA_SETTINGS  settings file (default: settings.json next to the binary)
//   VPA_WEB       web port (default 5000, which verpixeld polls)
//   VPA_UDP       PixTone port (default 7779), VPA_PIC picture port (default 7780)
var builder = WebApplication.CreateBuilder(args);
var webPort = int.TryParse(Environment.GetEnvironmentVariable("VPA_WEB"), out var wp) ? wp : PixToneProtocol.WebPort;
var udpPort = int.TryParse(Environment.GetEnvironmentVariable("VPA_UDP"), out var up) ? up : PixToneProtocol.Port;
var picPort = int.TryParse(Environment.GetEnvironmentVariable("VPA_PIC"), out var pp) ? pp : Board.PicturePort;
builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(webPort));
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("board");

var settingsPath = PanelSettings.DefaultPath;
var settings = PanelSettings.Load(settingsPath);
using var board = new Board(settings, settingsPath, log, udpPort, picPort);
var hostApi = new HostApi(board, log);
board.VolumeOverride = hostApi.StepVolume;
var queue = new MusicQueue(board, hostApi, log);
var weather = new WeatherService(board, hostApi, log);
var hub = new UiHub(board, log, hostApi, queue, weather);
board.Start();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // The kiosk page should pick up a new version after a deploy without clearing a cache.
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache"
});

// verpixeld's API for the page (radio search, music, library, layouts, alarms), see HostApi.
app.Map("/vp/{**path}", (HttpContext ctx, string? path) => hostApi.Forward(ctx, path ?? ""));
app.MapGet("/walls/{wall}/{**path}", (HttpContext ctx, string wall, string? path) => hostApi.ForwardWall(ctx, wall, path ?? ""));
app.Map("/cam/{**path}", (HttpContext ctx, string? path) => hostApi.ForwardCameras(ctx, path ?? ""));

app.MapGet("/status", () => Results.Text(Status.Json(board).ToJsonString(), "application/json"));

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = 400;
        return;
    }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.Serve(ws, ctx.RequestAborted);
});

log.LogInformation("verpixeld audio board {Version} on http://{Ip}:{Port}/", Status.Version, Status.LocalIp(), webPort);
app.Run();
