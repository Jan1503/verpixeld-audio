using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace VerpixeldAudio;

/// <summary>
///     verpixeld's API for the panel page. The page asks /vp/&lt;path&gt;; this forwards it to the address
///     verpixeld sent ('VAPI') or the one set by hand. Going through the panel service spares the page the
///     self-signed certificate and cross-origin rules, and nothing has to be configured on the page.
/// </summary>
public sealed class HostApi
{
    /// <summary>verpixeld does not take this request's address as its own web address.</summary>
    public const string ProxyHeader = "X-Panel-Proxy";

    private readonly Board _board;
    private readonly HttpClient _http;
    private readonly ILogger? _log;

    public HostApi(Board board, ILogger? log = null)
    {
        _board = board;
        _log = log;
        var handler = new SocketsHttpHandler
        {
            // verpixeld in the LAN uses a self-signed certificate.
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.Add(ProxyHeader, "1");
        // verpixeld redirects plain HTTP to HTTPS unless asked not to.
        _http.DefaultRequestHeaders.Add("X-Allow-HTTP", "1");
    }

    /// <summary>The address of the wall this panel shows.</summary>
    public string? BaseUrl => Combine(_board.Settings.VerpixeldUrl, _board.Host.HostUrl);

    /// <summary>
    ///     An address set by hand replaces computer and port only. Which wall it is (the path, /wall/&lt;id&gt;) always
    ///     comes from verpixeld, or the panel could not change its wall.
    /// </summary>
    internal static string? Combine(string? byHand, string? sent)
    {
        sent = sent?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(byHand)) return sent;
        byHand = byHand.TrimEnd('/');
        return Uri.TryCreate(sent, UriKind.Absolute, out var s) && Uri.TryCreate(byHand, UriKind.Absolute, out var h)
            ? h.GetLeftPart(UriPartial.Authority) + s.AbsolutePath.TrimEnd('/')
            : byHand;
    }

    /// <summary>go2rtc for the camera page: set by hand, else verpixeld's host on port 1984.</summary>
    public string? CamerasUrl
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_board.Settings.CamerasUrl)) return _board.Settings.CamerasUrl;
            return Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) ? $"http://{u.Host}:1984" : null;
        }
    }

    /// <summary>Forwards one request from the page to verpixeld.</summary>
    public Task Forward(HttpContext ctx, string path) => Forward(ctx, path, BaseUrl, "verpixeld has not sent its address yet");

    /// <summary>Forwards a request to any wall, for the pictures to choose from.</summary>
    public Task ForwardWall(HttpContext ctx, string wall, string path) => Forward(ctx, $"wall/{Uri.EscapeDataString(wall)}/{path}",
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : null,
        "verpixeld has not sent its address yet");

    /// <summary>Forwards a request to go2rtc (the camera list; pictures and video load directly).</summary>
    public Task ForwardCameras(HttpContext ctx, string path) => Forward(ctx, path, CamerasUrl, "no camera address");

    private async Task Forward(HttpContext ctx, string path, string? baseUrl, string missing)
    {
        if (baseUrl == null)
        {
            ctx.Response.StatusCode = 503;
            await ctx.Response.WriteAsJsonAsync(new { success = false, message = missing });
            return;
        }
        var target = $"{baseUrl}/{path.TrimStart('/')}{ctx.Request.QueryString}";
        using var request = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
        {
            var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            request.Content = new ByteArrayContent(ms.ToArray());
            if (ctx.Request.ContentType is { } type)
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        }
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
            ctx.Response.StatusCode = (int)response.StatusCode;
            // Real failures only: a 404 for a folder without a picture is normal.
            var code = (int)response.StatusCode;
            if (code >= 500 || (code >= 400 && ctx.Request.Method != "GET"))
                _log?.LogWarning("{Method} {Path}: {Status}", ctx.Request.Method, path, code);
            if (response.Content.Headers.ContentType is { } ct) ctx.Response.ContentType = ct.ToString();
            ctx.Response.Headers.CacheControl = "no-store";
            await response.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log?.LogWarning("{Method} {Path}: {Message}", ctx.Request.Method, path, ex.Message);
            if (ctx.Response.HasStarted) return;
            ctx.Response.StatusCode = 502;
            await ctx.Response.WriteAsJsonAsync(new { success = false, message = "no answer: " + ex.Message });
        }
    }

    /// <summary>The volume keys: verpixeld's volume up or down by <paramref name="step" />, 0 toggles mute.</summary>
    public bool StepVolume(int step)
    {
        if (BaseUrl == null) return false;
        _ = Task.Run(async () =>
        {
            try
            {
                if (step == 0)
                {
                    await PostAsync("/api/audio/mute/toggle", new { });
                    return;
                }
                var status = JsonNode.Parse(await _http.GetStringAsync($"{BaseUrl}/api/media/status?lite=true"));
                var data = status?["data"] ?? status;
                var vol = (int?)data?["volume"] ?? 50;
                await PostAsync($"/api/audio/volume?volume={Math.Clamp(vol + step, 0, 100)}", new { });
            }
            catch (Exception ex)
            {
                _log?.LogDebug("volume: {Message}", ex.Message);
            }
        });
        return true;
    }

    /// <summary>A POST from the service itself, as JSON; null when verpixeld does not answer.</summary>
    public Task<JsonNode?> PostAsync(string path, object body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, path, body, ct);

    /// <summary>A call from the service itself (music queue, weather), as JSON; null when verpixeld does not answer.</summary>
    public async Task<JsonNode?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct = default)
    {
        var baseUrl = BaseUrl;
        if (baseUrl == null) return null;
        try
        {
            using var request = new HttpRequestMessage(method, $"{baseUrl}/{path.TrimStart('/')}");
            if (body != null)
                request.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8,
                    "application/json");
            using var response = await _http.SendAsync(request, ct);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch
        {
            return null;
        }
    }
}
