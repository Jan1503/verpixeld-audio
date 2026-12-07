using System.Text.Json.Nodes;

namespace VerpixeldAudio;

/// <summary>
///     The music queue for the page. It lives in verpixeld now (<c>/api/music/queue</c>), shared by every panel
///     and the web UI; verpixeld also moves it on when a song ends and takes the panels' Next and Play for it.
///     This keeps a copy of verpixeld's queue for the page's state (fetched every 2 s while a page is open, and
///     right after each change) and forwards the page's requests.
/// </summary>
public sealed class MusicQueue
{
    public sealed record Item(string Id, string Url, string Title, string Artist, string? Duration, bool Video);

    private readonly Board _board;
    private readonly HostApi _api;
    private readonly ILogger _log;
    private JsonObject _state = Empty();
    private string _signature = "";
    private string? _lastNotice;

    public event Action? Changed;

    /// <summary>A note for the page (a song that could not be played).</summary>
    public event Action<string>? Notice;

    public MusicQueue(Board board, HostApi api, ILogger log)
    {
        _board = board;
        _api = api;
        _log = log;
        _ = Task.Run(Loop);
    }

    private static JsonObject Empty() => new()
    {
        ["waiting"] = false, ["video"] = false, ["current"] = null, ["items"] = new JsonArray()
    };

    public JsonObject Json()
    {
        lock (this) return (JsonObject)_state.DeepClone();
    }

    public Task Add(Item item, string where) => Call(HttpMethod.Post, "/api/music/queue", new
    {
        id = item.Id, url = item.Url, title = item.Title, artist = item.Artist, duration = item.Duration, where
    });

    public Task Remove(int index) => Call(HttpMethod.Delete, $"/api/music/queue/{index}", null);

    public Task Clear() => Call(HttpMethod.Post, "/api/music/queue/clear", new { });

    public Task Skip() => Call(HttpMethod.Post, "/api/music/queue/skip", new { });

    public Task SetVideo(bool on) => Call(HttpMethod.Post, $"/api/music/queue/video?on={(on ? "true" : "false")}", new { });

    private async Task Call(HttpMethod method, string path, object? body)
    {
        var reply = await _api.SendAsync(method, path, body);
        if (reply?["success"]?.GetValue<bool>() == true && reply["data"] is JsonObject data) Take(data);
        else
        {
            var why = (string?)reply?["error"] ?? (string?)reply?["message"] ?? "verpixeld does not answer";
            _log.LogWarning("queue {Path}: {Message}", path, why);
            Notice?.Invoke("Queue: " + why);
        }
    }

    private async Task Loop()
    {
        while (true)
        {
            await Task.Delay(2000).ConfigureAwait(false);
            if (_board.UiClients == 0) continue;
            try
            {
                var reply = await _api.SendAsync(HttpMethod.Get, "/api/music/queue", null);
                if (reply?["success"]?.GetValue<bool>() == true && reply["data"] is JsonObject data) Take(data);
            }
            catch (Exception ex)
            {
                _log.LogDebug("queue: {Message}", ex.Message);
            }
        }
    }

    private void Take(JsonObject data)
    {
        var notice = (string?)data["notice"];
        var noticeKey = notice == null ? null : notice + "|" + (string?)data["noticeAt"];
        data.Remove("notice");
        data.Remove("noticeAt");
        var sig = data.ToJsonString();
        bool changed;
        lock (this)
        {
            changed = sig != _signature;
            _signature = sig;
            _state = data;
        }
        if (changed) Changed?.Invoke();
        if (noticeKey != null && noticeKey != _lastNotice)
        {
            // The first answer after a start only learns the old note.
            if (_lastNotice != null || changed) Notice?.Invoke(notice!);
        }
        _lastNotice = noticeKey ?? _lastNotice;
    }
}
