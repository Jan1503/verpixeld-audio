using System.Text.Json.Nodes;
using PixTone;

namespace VerpixeldAudio;

/// <summary>
///     A queue for songs picked on the panel (YouTube Music through verpixeld). It lives in the service, so it
///     carries on when the page reloads. When a song the queue started ends by itself (stopped near its end),
///     the next one plays; Stop on the panel ends the queue run.
/// </summary>
public sealed class MusicQueue
{
    public sealed record Item(string Id, string Url, string Title, string Artist, string? Duration, bool Video);

    private readonly Board _board;
    private readonly HostApi _api;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly List<Item> _items = [];
    private Item? _current;
    // The last song the queue started, while nothing else played after it: play after a stop starts it again.
    private Item? _resume;
    private DateTime _startedAt;
    private bool _sawPlaying;
    private PlayState _last;
    private uint _lastPos, _lastDur;

    public event Action? Changed;

    /// <summary>
    ///     Songs play as video on the wall (true) or as sound only. One switch for the queue, read when a song
    ///     starts; switched while a song plays, the song starts again that way at the same spot.
    /// </summary>
    public bool Video { get; private set; }

    /// <summary>A note for the page (a song that could not be played).</summary>
    public event Action<string>? Notice;

    public MusicQueue(Board board, HostApi api, ILogger log)
    {
        _board = board;
        _api = api;
        _log = log;
        board.Host.Changed += Watch;
        board.KeySent += key =>
        {
            if (key == PanelKey.Stop) Stop();
        };
        board.PlayOverride = () =>
        {
            Item? again;
            lock (_gate) again = _resume;
            if (again == null || _board.Host.State != PlayState.Stopped) return false;
            _ = Task.Run(() => Play(again));
            return true;
        };
        board.NextOverride = () =>
        {
            lock (_gate)
                if (_items.Count == 0) return false;
            _ = Task.Run(PlayNext);
            return true;
        };
    }

    public JsonObject Json()
    {
        lock (_gate)
            return new JsonObject
            {
                // Something else plays and the queue waits for it (the page offers to start the queue).
                ["waiting"] = _current == null && _items.Count > 0 && _board.Host.State == PlayState.Playing,
                ["video"] = Video,
                ["current"] = _current == null ? null : ItemJson(_current),
                ["items"] = new JsonArray(_items.Select(i => (JsonNode)ItemJson(i)).ToArray())
            };
    }

    private static JsonObject ItemJson(Item i) => new()
    {
        ["id"] = i.Id, ["url"] = i.Url, ["title"] = i.Title, ["artist"] = i.Artist, ["duration"] = i.Duration,
        ["video"] = i.Video
    };

    /// <summary>Plays now (the queue stays), next (front) or last.</summary>
    public async Task Add(Item item, string where)
    {
        if (where == "now")
        {
            await Play(item);
            return;
        }
        lock (_gate)
        {
            if (where == "next") _items.Insert(0, item);
            else _items.Add(item);
        }
        Changed?.Invoke();
        // Nothing playing (or only paused): start right away. While something else plays, the song waits;
        // the page says that the next button starts it.
        if (_board.Host.State != PlayState.Playing && _current == null) await PlayNext();
    }

    /// <summary>Video on the wall or sound only; a queue song that plays now switches at the same spot.</summary>
    public async Task SetVideo(bool on)
    {
        if (on == Video) return;
        Video = on;
        Changed?.Invoke();
        Item? current;
        lock (_gate) current = _current;
        if (current == null || _board.Host.State != PlayState.Playing) return;
        var at = _board.Host.ExpectedPositionMs();
        await Play(current);
        if (at < 5000) return;
        // Wait for the new start, then back to where it was.
        for (var i = 0; i < 40 && _board.Host.State != PlayState.Playing; i++) await Task.Delay(250);
        await Task.Delay(1500);
        await _api.PostAsync(FormattableString.Invariant($"/api/media/seek?position={at / 1000.0:0.#}"), new { });
    }

    public void Remove(int index)
    {
        lock (_gate)
            if (index >= 0 && index < _items.Count) _items.RemoveAt(index);
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_gate) _items.Clear();
        Changed?.Invoke();
    }

    public async Task Skip() => await PlayNext();

    private void Stop()
    {
        lock (_gate) _current = null;
        Changed?.Invoke();
    }

    private async Task PlayNext()
    {
        Item? next;
        lock (_gate)
        {
            next = _items.FirstOrDefault();
            if (next != null) _items.RemoveAt(0);
        }
        if (next == null)
        {
            Stop();
            return;
        }
        await Play(next);
    }

    private async Task Play(Item item)
    {
        lock (_gate)
        {
            _current = item;
            _resume = item;
            _startedAt = DateTime.UtcNow;
            _sawPlaying = false;
        }
        Changed?.Invoke();
        var reply = await _api.PostAsync("/api/music/play", new
        {
            url = item.Url, title = item.Title, artist = item.Artist, audioOnly = !Video
        });
        if (reply?["success"]?.GetValue<bool>() == true) return;
        var why = (string?)reply?["message"] ?? "verpixeld does not answer";
        _log.LogWarning("queue: {Title} did not start: {Message}", item.Title, why);
        Notice?.Invoke($"{item.Title} could not be played: {why}");
        bool more;
        lock (_gate)
        {
            _current = null;
            more = _items.Count > 0;
        }
        Changed?.Invoke();
        // On to the next song; each one is tried once.
        if (more)
        {
            await Task.Delay(1500);
            await PlayNext();
        }
    }

    /// <summary>Play state from verpixeld: a queued song that stopped by itself moves the queue on.</summary>
    private void Watch()
    {
        var state = _board.Host.State;
        var prev = _last;
        _last = state;
        Item? current;
        lock (_gate)
        {
            current = _current;
            if (current != null && state == PlayState.Playing) _sawPlaying = true;
            // Something else plays (radio, a film): play after a stop belongs to verpixeld again.
            if (current == null && state == PlayState.Playing) _resume = null;
            if (state == PlayState.Playing)
            {
                _lastPos = _board.Host.ExpectedPositionMs();
                _lastDur = _board.Host.DurationMs;
            }
        }
        if (current == null || state != PlayState.Stopped || prev == PlayState.Stopped) return;
        // Starting a song passes through "stopped"; only count a stop after it played for a while.
        if (!_sawPlaying || DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(8)) return;
        // Ended by itself: near its end. Stopped in the middle (another panel, the web UI): the queue waits.
        if (_lastDur > 0 && _lastPos + 6000 < _lastDur)
        {
            Stop();
            return;
        }
        _ = Task.Run(PlayNext);
    }
}
