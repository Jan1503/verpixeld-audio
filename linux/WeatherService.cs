using System.Globalization;
using System.Text.Json.Nodes;

namespace VerpixeldAudio;

/// <summary>
///     Weather for the screensaver, for the place set on the MORE page: from verpixeld's
///     <c>/api/weather</c> (open-meteo.com behind it, one request per place for all panels), every 15 minutes.
/// </summary>
public sealed class WeatherService
{
    private readonly Board _board;
    private readonly HostApi _api;
    private readonly ILogger _log;
    private (double Lat, double Lon) _for;
    private DateTime _next = DateTime.MinValue;

    public JsonObject? Now { get; private set; }
    public event Action? Changed;

    public WeatherService(Board board, HostApi api, ILogger log)
    {
        _board = board;
        _api = api;
        _log = log;
        _ = Task.Run(Loop);
    }

    /// <summary>Fetch again at once (the place changed).</summary>
    public void Refresh() => _next = DateTime.MinValue;

    private async Task Loop()
    {
        while (true)
        {
            try
            {
                var s = _board.Settings;
                var place = (s.WeatherLat, s.WeatherLon);
                if (string.IsNullOrWhiteSpace(s.WeatherPlace))
                {
                    if (Now != null) { Now = null; Changed?.Invoke(); }
                }
                else if (DateTime.UtcNow >= _next || place != _for)
                {
                    _for = place;
                    _next = DateTime.UtcNow.AddMinutes(15);
                    var path = string.Create(CultureInfo.InvariantCulture,
                        $"/api/weather?lat={s.WeatherLat:0.####}&lon={s.WeatherLon:0.####}&place={Uri.EscapeDataString(s.WeatherPlace)}");
                    var reply = await _api.SendAsync(HttpMethod.Get, path, null);
                    if (reply?["success"]?.GetValue<bool>() == true && reply["data"] is JsonObject data)
                    {
                        Now = data;
                        Changed?.Invoke();
                    }
                    else _next = DateTime.UtcNow.AddMinutes(2);
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug("weather: {Message}", ex.Message);
                _next = DateTime.UtcNow.AddMinutes(2);
            }
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }
}
