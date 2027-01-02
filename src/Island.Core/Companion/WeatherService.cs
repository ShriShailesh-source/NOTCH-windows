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
    Error = 5,
    CityNotFound = 6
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
    /// <summary>The city as it was typed, which may differ from the name it was found under.</summary>
    public string Query { get; init; } = string.Empty;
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

    public string FreshnessText(DateTimeOffset now)
    {
        if (LastUpdatedUtc is not { } at) return string.Empty;
        string time = ClockFormat.Short(at.LocalDateTime);
        if (at.LocalDateTime.Date != now.LocalDateTime.Date)
            time = $"{at.LocalDateTime:MMM d}, {time}";
        return Status switch
        {
            WeatherStatus.Live => $"Updated {time}",
            WeatherStatus.CachedOffline => $"Offline · from {time}",
            _ => $"From {time}"
        };
    }

    /// <summary>A failed check is worth repeating soon; anything else can wait.</summary>
    [JsonIgnore]
    public TimeSpan AskAgainAfter => Status is WeatherStatus.CachedOffline or WeatherStatus.Error
        ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(25);

    /// <summary>The city's own clock, known from its sunrise.</summary>
    public DateTimeOffset CityTime(DateTimeOffset now) => SunriseLocal is { } rise ? now.ToOffset(rise.Offset) : now;

    public bool IsNight(DateTimeOffset now)
    {
        var time = CityTime(now).TimeOfDay;
        return time < (SunriseLocal?.TimeOfDay ?? TimeSpan.FromHours(6)) || time > (SunsetLocal?.TimeOfDay ?? TimeSpan.FromHours(18.5));
    }

    /// <summary>Whether this is the weather of the city that was typed.</summary>
    public bool IsFor(string query) => Query.Length > 0
        ? Query.Equals(query, StringComparison.OrdinalIgnoreCase)
        : LocationDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase); // saved by an older version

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
                _cached.IsFor(query) &&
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
                return FallbackOnFailure(WeatherStatus.RateLimited, Busy, now, query);

            geoResp.EnsureSuccessStatusCode();
            var geoJson = await geoResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var geoDoc = JsonDocument.Parse(geoJson);
            if (!geoDoc.RootElement.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array ||
                results.GetArrayLength() == 0)
            {
                // Another city's weather must not stand in for this one
                var notFound = new WeatherSnapshot
                {
                    Status = WeatherStatus.CityNotFound,
                    StatusDetail = $"Couldn't find \"{query}\". Check the spelling.",
                    Query = query
                };
                lock (_sync) _cached = notFound;
                return notFound;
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
                return FallbackOnFailure(WeatherStatus.RateLimited, Busy, now, query);

            fcResp.EnsureSuccessStatusCode();
            var fcJson = await fcResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseForecast(fcJson, displayLoc, now) with { Query = query };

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
            return FallbackOnFailure(WeatherStatus.Error, "Couldn't get the weather. Are you online?", now, query);
        }
    }

    private const string Busy = "The weather service is busy. Try again later.";

    private WeatherSnapshot FallbackOnFailure(WeatherStatus errorStatus, string detail, DateTimeOffset now, string query)
    {
        lock (_sync)
        {
            if (_cached.TemperatureC.HasValue && _cached.LastUpdatedUtc.HasValue && _cached.IsFor(query))
            {
                var offlineCached = _cached with
                {
                    Status = errorStatus == WeatherStatus.RateLimited ? WeatherStatus.RateLimited : WeatherStatus.CachedOffline,
                    StatusDetail = detail
                };
                _cached = offlineCached;
                return offlineCached;
            }

            var emptyErr = new WeatherSnapshot
            {
                Status = errorStatus,
                StatusDetail = detail,
                LastUpdatedUtc = now,
                Query = query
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

        // Times come in the city's own clock, without saying so
        var cityOffset = root.TryGetProperty("utc_offset_seconds", out var off) ? TimeSpan.FromSeconds(off.GetInt32()) : (TimeSpan?)null;
        DateTimeOffset? CityTime(string? text)
            => !DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? null
                : cityOffset is { } o ? new DateTimeOffset(t, o) : new DateTimeOffset(t);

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

            for (int i = 0; i < times.GetArrayLength() && hourlyList.Count < 8; i++)
            {
                if (CityTime(times[i].GetString()) is not { } t)
                    continue;
                if (t < nowUtc.AddHours(-1))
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
                DateTimeOffset? sr = sunrises.ValueKind == JsonValueKind.Array && i < sunrises.GetArrayLength() ? CityTime(sunrises[i].GetString()) : null;
                DateTimeOffset? ss = sunsets.ValueKind == JsonValueKind.Array && i < sunsets.GetArrayLength() ? CityTime(sunsets[i].GetString()) : null;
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
        56 or 57 => "Freezing drizzle",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        85 or 86 => "Snow showers",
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
