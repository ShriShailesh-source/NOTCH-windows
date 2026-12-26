global using ClockFormat = Island.Core.Utilities.ClockFormat;

using System.Globalization;

namespace Island.Core.Utilities;

/// <summary>The one place that decides how a time of day looks, following the 24-hour clock setting.</summary>
public static class ClockFormat
{
    public static bool Use24Hour { get; set; } = true;

    /// <summary>"14:30" or "2:30 PM". The value is shown as given, with no time zone change.</summary>
    public static string Short(IFormattable? time)
        => time?.ToString(Use24Hour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>The same with seconds.</summary>
    public static string Long(IFormattable? time)
        => time?.ToString(Use24Hour ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.InvariantCulture) ?? string.Empty;
}
