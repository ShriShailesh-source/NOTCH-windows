using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Island.Core.Services;

namespace Island.Core.Utilities;

public enum CurrencyRateStatus
{
    Unavailable = 0,
    Live = 1,
    CachedStale = 2
}

public sealed class ExchangeRateCacheData
{
    public string SourceName { get; set; } = "ExchangeRate-API (Open)";
    public string BaseCurrency { get; set; } = "USD";
    public DateTimeOffset? RatesUpdatedUtc { get; set; }
    public DateTimeOffset? FetchedAtUtc { get; set; }
    public Dictionary<string, double> RatesFromUsd { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record CurrencyConversionResult(
    bool Success,
    double ConvertedAmount,
    double? EffectiveRate,
    CurrencyRateStatus Status,
    DateTimeOffset? RatesUpdatedUtc,
    string SourceLabel,
    string FormattedResult,
    string StatusBanner,
    bool IsManualRate);

public sealed record CurrencyOption(string Code, string Name)
{
    public string DisplayLabel => $"{Code} · {Name}";
    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Legitimate local-caching FX rate provider backed by https://open.er-api.com/v6/latest/USD
/// with explicit timestamps, stale/offline reporting, and optional user-entered manual rate override.
/// Never invents exchange rates when offline or uncached.
/// </summary>
public sealed class CurrencyExchangeService : IDisposable
{
    public static readonly IReadOnlyList<CurrencyOption> SupportedCurrencies = new CurrencyOption[]
    {
        new("INR", "Indian Rupee"),
        new("USD", "US Dollar"),
        new("EUR", "Euro"),
        new("GBP", "British Pound"),
        new("JPY", "Japanese Yen"),
        new("SGD", "Singapore Dollar"),
        new("AED", "UAE Dirham"),
        new("AUD", "Australian Dollar"),
        new("CAD", "Canadian Dollar"),
        new("CHF", "Swiss Franc")
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _cachePath;
    private readonly Func<CancellationToken, Task<string>> _fetcher;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _sync = new();
    private readonly HttpClient? _ownedClient;

    private ExchangeRateCacheData _cache = new();
    private bool _lastFetchSucceeded;
    private string _lastFetchError = string.Empty;

    public CurrencyExchangeService(
        string? cachePath = null,
        Func<CancellationToken, Task<string>>? customFetcher = null,
        Func<DateTimeOffset>? clock = null)
    {
        _cachePath = string.IsNullOrWhiteSpace(cachePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "exchange-rates-cache.json")
            : cachePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (customFetcher is not null)
        {
            _fetcher = customFetcher;
        }
        else
        {
            _ownedClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _ownedClient.DefaultRequestHeaders.UserAgent.ParseAdd("ISLAND-Windows/8.0");
            _fetcher = ct => _ownedClient.GetStringAsync("https://open.er-api.com/v6/latest/USD", ct);
        }

        LoadCache();
    }

    public CurrencyRateStatus CurrentStatus
    {
        get
        {
            lock (_sync)
            {
                if (_cache.RatesFromUsd.Count == 0 || !_cache.RatesUpdatedUtc.HasValue)
                    return CurrencyRateStatus.Unavailable;

                var age = _clock() - (_cache.FetchedAtUtc ?? _cache.RatesUpdatedUtc.Value);
                if (!_lastFetchSucceeded && _cache.FetchedAtUtc.HasValue && age > TimeSpan.FromHours(24))
                    return CurrencyRateStatus.CachedStale;

                return _lastFetchSucceeded || age <= TimeSpan.FromHours(24)
                    ? CurrencyRateStatus.Live
                    : CurrencyRateStatus.CachedStale;
            }
        }
    }

    public ExchangeRateCacheData GetCacheSnapshot()
    {
        lock (_sync)
        {
            return new ExchangeRateCacheData
            {
                SourceName = _cache.SourceName,
                BaseCurrency = _cache.BaseCurrency,
                RatesUpdatedUtc = _cache.RatesUpdatedUtc,
                FetchedAtUtc = _cache.FetchedAtUtc,
                RatesFromUsd = new Dictionary<string, double>(_cache.RatesFromUsd, StringComparer.OrdinalIgnoreCase)
            };
        }
    }

    public async Task<(bool Success, string Message)> RefreshRatesAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await _fetcher(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("rates", out var ratesEl) || ratesEl.ValueKind != JsonValueKind.Object)
                throw new FormatException("Missing rates payload");

            var parsed = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["USD"] = 1.0 };
            foreach (var prop in ratesEl.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out double val) && val > 0)
                    parsed[prop.Name.ToUpperInvariant()] = val;
            }

            if (parsed.Count < 5)
                throw new FormatException("Incomplete currency table");

            DateTimeOffset updatedUtc = _clock();
            if (root.TryGetProperty("time_last_update_unix", out var unixEl) && unixEl.TryGetInt64(out long unix))
                updatedUtc = DateTimeOffset.FromUnixTimeSeconds(unix);
            else if (root.TryGetProperty("time_last_update_utc", out var utcStr) &&
                     DateTimeOffset.TryParse(utcStr.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
                updatedUtc = dt;

            lock (_sync)
            {
                _cache = new ExchangeRateCacheData
                {
                    SourceName = "ExchangeRate-API (Open)",
                    BaseCurrency = "USD",
                    RatesUpdatedUtc = updatedUtc,
                    FetchedAtUtc = _clock(),
                    RatesFromUsd = parsed
                };
                _lastFetchSucceeded = true;
                _lastFetchError = string.Empty;
                SaveCacheLocked();
            }

            return (true, $"Updated {updatedUtc.ToLocalTime():MMM d}, {ClockFormat.Short(updatedUtc.ToLocalTime())}");
        }
        catch (OperationCanceledException)
        {
            return (false, "Cancelled");
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _lastFetchSucceeded = false;
                _lastFetchError = ex.Message;
            }
            AppLogger.Warn($"Currency refresh unavailable: {ex.Message}");
            return (false, $"Offline or unavailable: {ex.Message}");
        }
    }

    public CurrencyConversionResult Convert(double amount, string fromCode, string toCode, double? manualRate = null)
    {
        if (double.IsNaN(amount) || double.IsInfinity(amount))
        {
            return new CurrencyConversionResult(
                false, 0, null, CurrentStatus, null, "Manual", "Invalid amount", "Enter a valid number", false);
        }

        string from = (fromCode ?? "INR").Trim().ToUpperInvariant();
        string to = (toCode ?? "USD").Trim().ToUpperInvariant();

        if (manualRate.HasValue)
        {
            if (manualRate.Value <= 0 || double.IsNaN(manualRate.Value) || double.IsInfinity(manualRate.Value))
            {
                return new CurrencyConversionResult(
                    false, 0, null, CurrentStatus, null, "Manual Rate", "Enter a rate > 0", $"Enter manual rate for 1 {from} → {to}", true);
            }

            double val = amount * manualRate.Value;
            return new CurrencyConversionResult(
                true,
                val,
                manualRate.Value,
                CurrentStatus,
                null,
                "Manual Rate",
                FormatCurrencyAmount(val, to),
                $"Manual rate · 1 {from} = {manualRate.Value.ToString("G6", CultureInfo.InvariantCulture)} {to}",
                true);
        }

        ExchangeRateCacheData snap;
        CurrencyRateStatus status;
        string fetchErr;
        lock (_sync)
        {
            snap = GetCacheSnapshot();
            status = CurrentStatus;
            fetchErr = _lastFetchError;
        }

        if (snap.RatesFromUsd.Count == 0 ||
            !snap.RatesFromUsd.TryGetValue(from, out double rFrom) ||
            !snap.RatesFromUsd.TryGetValue(to, out double rTo) ||
            rFrom <= 0)
        {
            string note = string.IsNullOrWhiteSpace(fetchErr)
                ? "Rates not loaded yet — click Refresh or enable Manual Rate"
                : "Live rates unavailable — enable Manual Rate below";
            return new CurrencyConversionResult(
                false, 0, null, CurrencyRateStatus.Unavailable, snap.RatesUpdatedUtc, snap.SourceName, "Unavailable", note, false);
        }

        double effectiveRate = rTo / rFrom;
        double converted = amount * effectiveRate;
        string ts = snap.RatesUpdatedUtc.HasValue ? $"{snap.RatesUpdatedUtc.Value.ToLocalTime():MMM d}, {ClockFormat.Short(snap.RatesUpdatedUtc.Value.ToLocalTime())}" : "Unknown";
        string banner = status == CurrencyRateStatus.Live
            ? $"{snap.SourceName} · Updated {ts}"
            : $"Cached (stale/offline) · Last updated {ts}";

        return new CurrencyConversionResult(
            true,
            converted,
            effectiveRate,
            status,
            snap.RatesUpdatedUtc,
            snap.SourceName,
            FormatCurrencyAmount(converted, to),
            $"1 {from} = {effectiveRate.ToString("0.######", CultureInfo.InvariantCulture)} {to} · {banner}",
            false);
    }

    private static string FormatCurrencyAmount(double val, string code)
    {
        string decimals = code == "JPY" ? "N0" : "N2";
        if (Math.Abs(val) > 0 && Math.Abs(val) < 0.01 && code != "JPY")
            decimals = "N4";
        return $"{val.ToString(decimals, CultureInfo.InvariantCulture)} {code}";
    }

    private void LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath))
            {
                var loaded = JsonSerializer.Deserialize<ExchangeRateCacheData>(File.ReadAllText(_cachePath), JsonOptions);
                if (loaded is not null && loaded.RatesFromUsd.Count > 0)
                    _cache = loaded;
            }
        }
        catch { }
    }

    private void SaveCacheLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cache, JsonOptions));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch { }
    }

    public void Dispose() => _ownedClient?.Dispose();
}
