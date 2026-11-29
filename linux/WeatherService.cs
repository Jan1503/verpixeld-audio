using System.Globalization;
using System.Text.Json.Nodes;

namespace VerpixeldAudio;

/// <summary>
///     Weather for the screensaver from open-meteo.com (no key): now and today, every 15 minutes, for the place
///     set on the MORE page.
/// </summary>
public sealed class WeatherService
{
    private readonly Board _board;
    private readonly ILogger _log;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private (double Lat, double Lon) _for;
    private DateTime _next = DateTime.MinValue;

    public JsonObject? Now { get; private set; }
    public event Action? Changed;

    public WeatherService(Board board, ILogger log)
    {
        _board = board;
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
                    await Fetch(s.WeatherPlace, s.WeatherLat, s.WeatherLon);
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

    private async Task Fetch(string place, double lat, double lon)
    {
        var url = FormattableString.Invariant(
                      $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.####}&longitude={lon:0.####}") +
            "&current=temperature_2m,weather_code,is_day,wind_speed_10m" +
            "&daily=temperature_2m_max,temperature_2m_min,weather_code,precipitation_probability_max" +
            "&timezone=auto&forecast_days=3";
        var json = JsonNode.Parse(await _http.GetStringAsync(url));
        var cur = json?["current"];
        var daily = json?["daily"];
        if (cur == null || daily == null) return;
        var days = new JsonArray();
        for (var i = 0; i < 3; i++)
            days.Add(new JsonObject
            {
                ["date"] = (string?)daily["time"]?[i],
                ["max"] = (double?)daily["temperature_2m_max"]?[i],
                ["min"] = (double?)daily["temperature_2m_min"]?[i],
                ["code"] = (int?)daily["weather_code"]?[i],
                ["rain"] = (int?)daily["precipitation_probability_max"]?[i]
            });
        Now = new JsonObject
        {
            ["place"] = place,
            ["temp"] = (double?)cur["temperature_2m"],
            ["code"] = (int?)cur["weather_code"],
            ["day"] = (int?)cur["is_day"] == 1,
            ["wind"] = (double?)cur["wind_speed_10m"],
            ["days"] = days
        };
        Changed?.Invoke();
    }
}
