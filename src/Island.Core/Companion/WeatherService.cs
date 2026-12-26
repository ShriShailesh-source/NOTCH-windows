using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Services;

namespace Island.Core.Companion;

public enum WeatherStatus
{
    Disabled = 0,
    Unconfigured = 1,
    Live = 2,
    CachedOffline = 3,
    RateLimited = 4,
    Error = 5
}

public sealed record HourlyWeatherPoint(
    DateTimeOffset TimeLocal,
    double TemperatureC,
    int PrecipitationProbability,
    int WeatherCode,
    string ConditionLabel);

public sealed record DailyWeatherPoint(
    DateOnly Date,
    double TempMinC,
    double TempMaxC,
    int PrecipitationProbabilityMax,
    int WeatherCode,
    string ConditionLabel,
    DateTimeOffset? SunriseLocal,
    DateTimeOffset? SunsetLocal);

public sealed record WeatherSnapshot
{
    public WeatherStatus Status { get; init; } = WeatherStatus.Unconfigured;
    public string StatusDetail { get; init; } = "Set a city in Daily Companion or Settings to view forecasts.";
    public string LocationDisplayName { get; init; } = string.Empty;
    public double? TemperatureC { get; init; }
    public double? FeelsLikeC { get; init; }
    public int? HumidityPercent { get; init; }
    public double? WindSpeedKmh { get; init; }
    public int? RainProbabilityPercent { get; init; }
    public string ConditionLabel { get; init; } = string.Empty;
    public DateTimeOffset? SunriseLocal { get; init; }
    public DateTimeOffset? SunsetLocal { get; init; }
    public DateTimeOffset? LastUpdatedUtc { get; init; }
    public IReadOnlyList<HourlyWeatherPoint> Hourly { get; init; } = Array.Empty<HourlyWeatherPoint>();
    public IReadOnlyList<DailyWeatherPoint> Daily { get; init; } = Array.Empty<DailyWeatherPoint>();

    public static string FormatTemp(double? tempC, string unit)
    {
        if (!tempC.HasValue) return "--";
        if (string.Equals(unit, "F", StringComparison.OrdinalIgnoreCase))
            return $"{(tempC.Value * 9.0 / 5.0) + 32.0:0}°F";
        return $"{tempC.Value:0}°C";
    }
}

/// <summary>
/// Legitimate Open-Meteo HTTPS forecast client with local timestamped disk cache,
/// offline/rate-limit grace handling, manual location configuration, and zero fabricated forecasts.
/// </summary>
public sealed class WeatherService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _cachePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _sync = new();
    private WeatherSnapshot _cached = new();

    public WeatherSnapshot Current
    {
        get { lock (_sync) return _cached; }
    }

    public WeatherService(
        string? customCachePath = null,
        HttpMessageHandler? handler = null,
        Func<DateTimeOffset>? clock = null)
    {
        _cachePath = string.IsNullOrWhiteSpace(customCachePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "weather-cache.json")
            : customCachePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _ownsHttp = handler is null;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ISLAND-Desktop-Companion/8.0");
        LoadCacheInternal();
    }

    public async Task<WeatherSnapshot> RefreshAsync(string? locationQuery, bool enabled = true, bool force = false, CancellationToken ct = default)
    {
        if (!enabled)
        {
            var disabled = new WeatherSnapshot
            {
                Status = WeatherStatus.Disabled,
                StatusDetail = "Weather module is disabled in Preferences."
            };
            lock (_sync) _cached = disabled;
            return disabled;
        }

        var query = (locationQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            var unconf = new WeatherSnapshot
            {
                Status = WeatherStatus.Unconfigured,
                StatusDetail = "Enter a city name to fetch local weather (Open-Meteo)."
            };
            lock (_sync) _cached = unconf;
            return unconf;
        }

        var now = _clock();
        lock (_sync)
        {
            if (!force &&
                _cached.Status == WeatherStatus.Live &&
                _cached.LastUpdatedUtc.HasValue &&
                _cached.LocationDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (now - _cached.LastUpdatedUtc.Value) < TimeSpan.FromMinutes(25))
            {
                return _cached;
            }
        }

        try
        {
            var geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=1&language=en&format=json";
            using var geoResp = await _http.GetAsync(geoUrl, ct).ConfigureAwait(false);
            if (geoResp.StatusCode == HttpStatusCode.TooManyRequests)
                return FallbackOnFailure(WeatherStatus.RateLimited, "Weather provider rate limit reached.", now);

            geoResp.EnsureSuccessStatusCode();
            var geoJson = await geoResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var geoDoc = JsonDocument.Parse(geoJson);
            if (!geoDoc.RootElement.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() == 0)
            {
                return FallbackOnFailure(WeatherStatus.Error, $"Location '{query}' was not found.", now);
            }

            var loc = results[0];
            double lat = loc.GetProperty("latitude").GetDouble();
            double lon = loc.GetProperty("longitude").GetDouble();
            string city = loc.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? query : query;
            string country = loc.TryGetProperty("country_code", out var cEl) ? cEl.GetString() ?? string.Empty : string.Empty;
            string displayLoc = string.IsNullOrWhiteSpace(country) ? city : $"{city}, {country}";

            var fcUrl = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m,relative_humidity_2m,apparent_temperature,precipitation_probability,weather_code,wind_speed_10m&hourly=temperature_2m,precipitation_probability,weather_code&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,precipitation_probability_max&timezone=auto&forecast_days=5");

            using var fcResp = await _http.GetAsync(fcUrl, ct).ConfigureAwait(false);
            if (fcResp.StatusCode == HttpStatusCode.TooManyRequests)
                return FallbackOnFailure(WeatherStatus.RateLimited, "Weather provider rate limit reached.", now);

            fcResp.EnsureSuccessStatusCode();
            var fcJson = await fcResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseForecast(fcJson, displayLoc, now);

            lock (_sync)
            {
                _cached = parsed;
                SaveCacheLocked(parsed);
            }
            return parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Weather refresh offline/error: {ex.Message}");
            return FallbackOnFailure(WeatherStatus.Error, $"Offline or unreachable ({ex.GetType().Name}).", now);
        }
    }

    private WeatherSnapshot FallbackOnFailure(WeatherStatus errorStatus, string detail, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_cached.TemperatureC.HasValue && _cached.LastUpdatedUtc.HasValue)
            {
                var offlineCached = _cached with
                {
                    Status = errorStatus == WeatherStatus.RateLimited ? WeatherStatus.RateLimited : WeatherStatus.CachedOffline,
                    StatusDetail = $"{detail} Showing cached data from {ClockFormat.Short(_cached.LastUpdatedUtc.Value.LocalDateTime)}."
                };
                _cached = offlineCached;
                return offlineCached;
            }

            var emptyErr = new WeatherSnapshot
            {
                Status = errorStatus,
                StatusDetail = detail,
                LastUpdatedUtc = now
            };
            _cached = emptyErr;
            return emptyErr;
        }
    }

    private static WeatherSnapshot ParseForecast(string json, string displayLoc, DateTimeOffset nowUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var cur = root.GetProperty("current");

        int curCode = cur.TryGetProperty("weather_code", out var wc) ? wc.GetInt32() : 0;
        double curTemp = cur.GetProperty("temperature_2m").GetDouble();
        double feels = cur.TryGetProperty("apparent_temperature", out var fl) ? fl.GetDouble() : curTemp;
        int humidity = cur.TryGetProperty("relative_humidity_2m", out var hm) ? hm.GetInt32() : 0;
        double wind = cur.TryGetProperty("wind_speed_10m", out var wn) ? wn.GetDouble() : 0;
        int rain = cur.TryGetProperty("precipitation_probability", out var rp) ? rp.GetInt32() : 0;

        var hourlyList = new List<HourlyWeatherPoint>();
        if (root.TryGetProperty("hourly", out var hr))
        {
            var times = hr.GetProperty("time");
            var temps = hr.GetProperty("temperature_2m");
            var probs = hr.GetProperty("precipitation_probability");
            var codes = hr.GetProperty("weather_code");
            var localNow = nowUtc.LocalDateTime;

            for (int i = 0; i < times.GetArrayLength() && hourlyList.Count < 8; i++)
            {
                if (!DateTimeOffset.TryParse(times[i].GetString(), out var t))
                    continue;
                if (t.LocalDateTime < localNow.AddHours(-1))
                    continue;
                int c = codes[i].GetInt32();
                hourlyList.Add(new HourlyWeatherPoint(
                    t,
                    temps[i].GetDouble(),
                    probs[i].GetInt32(),
                    c,
                    DescribeWmoCode(c)));
            }
        }

        var dailyList = new List<DailyWeatherPoint>();
        if (root.TryGetProperty("daily", out var dy))
        {
            var dates = dy.GetProperty("time");
            var maxs = dy.GetProperty("temperature_2m_max");
            var mins = dy.GetProperty("temperature_2m_min");
            var codes = dy.GetProperty("weather_code");
            var probs = dy.GetProperty("precipitation_probability_max");
            dy.TryGetProperty("sunrise", out var sunrises);
            dy.TryGetProperty("sunset", out var sunsets);

            for (int i = 0; i < dates.GetArrayLength(); i++)
            {
                if (!DateOnly.TryParse(dates[i].GetString(), out var d))
                    continue;
                int c = codes[i].GetInt32();
                DateTimeOffset? sr = sunrises.ValueKind == JsonValueKind.Array && i < sunrises.GetArrayLength() && DateTimeOffset.TryParse(sunrises[i].GetString(), out var sro) ? sro : null;
                DateTimeOffset? ss = sunsets.ValueKind == JsonValueKind.Array && i < sunsets.GetArrayLength() && DateTimeOffset.TryParse(sunsets[i].GetString(), out var sso) ? sso : null;
                dailyList.Add(new DailyWeatherPoint(
                    d,
                    mins[i].GetDouble(),
                    maxs[i].GetDouble(),
                    probs[i].GetInt32(),
                    c,
                    DescribeWmoCode(c),
                    sr,
                    ss));
            }
        }

        return new WeatherSnapshot
        {
            Status = WeatherStatus.Live,
            StatusDetail = $"Open-Meteo · Updated {ClockFormat.Short(nowUtc.LocalDateTime)}",
            LocationDisplayName = displayLoc,
            TemperatureC = curTemp,
            FeelsLikeC = feels,
            HumidityPercent = humidity,
            WindSpeedKmh = wind,
            RainProbabilityPercent = rain,
            ConditionLabel = DescribeWmoCode(curCode),
            SunriseLocal = dailyList.Count > 0 ? dailyList[0].SunriseLocal : null,
            SunsetLocal = dailyList.Count > 0 ? dailyList[0].SunsetLocal : null,
            LastUpdatedUtc = nowUtc,
            Hourly = hourlyList,
            Daily = dailyList
        };
    }

    public static string DescribeWmoCode(int code) => code switch
    {
        0 => "Clear sky",
        1 or 2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Foggy",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 => "Snow",
        80 or 81 or 82 => "Rain showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Cloudy"
    };

    private void LoadCacheInternal()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var snap = JsonSerializer.Deserialize<WeatherSnapshot>(File.ReadAllText(_cachePath), JsonOptions);
                if (snap is not null)
                    _cached = snap;
            }
        }
        catch
        {
        }
    }

    private void SaveCacheLocked(WeatherSnapshot snap)
    {
        try
        {
            var dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, JsonOptions));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
