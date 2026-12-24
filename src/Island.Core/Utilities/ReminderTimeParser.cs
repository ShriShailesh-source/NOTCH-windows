using System.Globalization;
using System.Text.RegularExpressions;

namespace Island.Core.Utilities;

/// <summary>Reads "in 20 minutes", "at 5pm", "tomorrow at 9:30" out of a reminder request.</summary>
public static class ReminderTimeParser
{
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static DateTime Parse(string? text, DateTime now)
    {
        var s = text ?? string.Empty;

        var rel = Regex.Match(s, @"\bin\s+(\d{1,4})\s*(minutes?|mins?|hours?|hrs?|days?)\b", Opts);
        if (rel.Success)
        {
            int n = int.Parse(rel.Groups[1].Value, CultureInfo.InvariantCulture);
            return rel.Groups[2].Value[0] switch
            {
                'h' or 'H' => now.AddHours(n),
                'd' or 'D' => now.AddDays(n),
                _ => now.AddMinutes(n)
            };
        }

        bool tomorrow = Regex.IsMatch(s, @"\btomorrow\b", Opts);
        var at = Regex.Match(s, @"\bat\s+(\d{1,2})(?:[:.](\d{2}))?\s*(a\.?m\.?|p\.?m\.?)?(?![\w:])", Opts);
        if (!at.Success)
            at = Regex.Match(s, @"\b(\d{1,2})(?:[:.](\d{2}))?\s*(a\.?m\.?|p\.?m\.?)(?!\w)", Opts);

        if (at.Success)
        {
            int hour = int.Parse(at.Groups[1].Value, CultureInfo.InvariantCulture);
            int minute = at.Groups[2].Success ? int.Parse(at.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            var half = at.Groups[3].Value.ToLowerInvariant();
            if (hour <= 23 && minute <= 59 && (half.Length == 0 || hour is >= 1 and <= 12))
            {
                if (half.Length > 0) hour = hour % 12 + (half[0] == 'p' ? 12 : 0);
                var result = now.Date.AddHours(hour).AddMinutes(minute);
                if (tomorrow) return result.AddDays(1);
                if (result > now) return result;
                // "at 5" said after 5am most likely means 5pm.
                if (half.Length == 0 && hour is >= 1 and <= 11 && result.AddHours(12) > now) return result.AddHours(12);
                return result.AddDays(1);
            }
        }

        return now.Date.AddDays(1).AddHours(9);
    }
}
