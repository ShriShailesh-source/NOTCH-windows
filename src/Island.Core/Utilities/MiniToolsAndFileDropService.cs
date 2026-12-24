using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Island.Core.Services;

namespace Island.Core.Utilities;

public sealed record DroppedFileItem(
    string FullPath,
    string FileName,
    long SizeBytes,
    bool IsDirectory,
    DateTimeOffset DroppedUtc);

public sealed class MiniToolsState
{
    public string ActiveTab { get; set; } = "calc";
    public string LastCalcExpression { get; set; } = "(128 * 4) + 32";
    public string LastUnitCategory { get; set; } = "Length";
    public string LastUnitValue { get; set; } = "100";
    public string LastUnitFrom { get; set; } = "cm";
    public string LastUnitTo { get; set; } = "m";
    public string LastCurrencyAmount { get; set; } = "1000";
    public string LastCurrencyFrom { get; set; } = "INR";
    public string LastCurrencyTo { get; set; } = "USD";
    public bool UseManualCurrencyRate { get; set; }
    public string LastManualCurrencyRate { get; set; } = string.Empty;
    public string LastQrPayload { get; set; } = "https://notch.local";
    public string LastColorHex { get; set; } = "#1C1E26";
    public List<string> RecentColors { get; set; } = new();
}

/// <summary>
/// Persists Mini Tools inputs and recent color swatches across restarts in JSON.
/// </summary>
public sealed class MiniToolsStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _sync = new();
    private MiniToolsState _state = new();

    public MiniToolsStateStore(string? customPath = null)
    {
        _path = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "mini-tools-state.json")
            : customPath;
        Load();
    }

    public MiniToolsState GetSnapshot()
    {
        lock (_sync)
        {
            return new MiniToolsState
            {
                ActiveTab = _state.ActiveTab,
                LastCalcExpression = _state.LastCalcExpression,
                LastUnitCategory = _state.LastUnitCategory,
                LastUnitValue = _state.LastUnitValue,
                LastUnitFrom = _state.LastUnitFrom,
                LastUnitTo = _state.LastUnitTo,
                LastCurrencyAmount = _state.LastCurrencyAmount,
                LastCurrencyFrom = _state.LastCurrencyFrom,
                LastCurrencyTo = _state.LastCurrencyTo,
                UseManualCurrencyRate = _state.UseManualCurrencyRate,
                LastManualCurrencyRate = _state.LastManualCurrencyRate,
                LastQrPayload = _state.LastQrPayload,
                LastColorHex = _state.LastColorHex,
                RecentColors = new List<string>(_state.RecentColors)
            };
        }
    }

    public void Update(Action<MiniToolsState> mutator)
    {
        lock (_sync)
        {
            mutator(_state);
            SaveLocked();
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<MiniToolsState>(File.ReadAllText(_path), JsonOptions);
                if (loaded is not null)
                    _state = loaded;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"MiniTools state reload skipped: {ex.Message}");
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state, JsonOptions));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"MiniTools state save failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Unit definition metadata for category-aware Unit Converter UI and calculations.
/// </summary>
public sealed record UnitDefinition(
    string Code,
    string DisplayLabel,
    string Category,
    double FactorToBase)
{
    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Pure local Mini Tools math evaluator (safe recursive-descent parser), 8-category unit converter,
/// genuine ISO/IEC 18004 Byte-mode QR Code encoder (Versions 1-6, Error Correction Level M),
/// and File Drop safe folder/file operation service with restart persistence.
/// </summary>
public static class MiniToolsEngine
{
    public static readonly IReadOnlyList<string> UnitCategories = new[]
    {
        "Length",
        "Weight",
        "Temperature",
        "Speed",
        "Volume",
        "Area",
        "Time",
        "Digital Storage"
    };

    private static readonly IReadOnlyList<UnitDefinition> UnitDefinitions = new UnitDefinition[]
    {
        // 1. Length (base: m)
        new("mm", "mm (Millimetre)", "Length", 0.001),
        new("cm", "cm (Centimetre)", "Length", 0.01),
        new("m", "m (Metre)", "Length", 1.0),
        new("km", "km (Kilometre)", "Length", 1000.0),
        new("in", "in (Inch)", "Length", 0.0254),
        new("ft", "ft (Foot)", "Length", 0.3048),
        new("yd", "yd (Yard)", "Length", 0.9144),
        new("mi", "mi (Mile)", "Length", 1609.344),

        // 2. Weight / Mass (base: kg)
        new("mg", "mg (Milligram)", "Weight", 1e-6),
        new("g", "g (Gram)", "Weight", 0.001),
        new("kg", "kg (Kilogram)", "Weight", 1.0),
        new("t", "t (Metric tonne)", "Weight", 1000.0),
        new("oz", "oz (Ounce)", "Weight", 0.028349523125),
        new("lb", "lb (Pound)", "Weight", 0.45359237),

        // 3. Temperature (handled with affine formulas)
        new("C", "°C (Celsius)", "Temperature", 1.0),
        new("F", "°F (Fahrenheit)", "Temperature", 1.0),
        new("K", "K (Kelvin)", "Temperature", 1.0),

        // 4. Speed (base: m/s)
        new("m/s", "m/s (Metres/sec)", "Speed", 1.0),
        new("km/h", "km/h (Kilometres/hr)", "Speed", 1.0 / 3.6),
        new("mph", "mph (Miles/hr)", "Speed", 0.44704),

        // 5. Volume (base: mL)
        new("mL", "mL (Millilitre)", "Volume", 1.0),
        new("L", "L (Litre)", "Volume", 1000.0),
        new("gal", "gal (US Gallon)", "Volume", 3785.411784),
        new("cup", "cup (US Cup)", "Volume", 236.5882365),

        // 6. Area (base: m²)
        new("m²", "m² (Square metre)", "Area", 1.0),
        new("km²", "km² (Square kilometre)", "Area", 1_000_000.0),
        new("ft²", "ft² (Square foot)", "Area", 0.09290304),
        new("acre", "acre (Acre)", "Area", 4046.8564224),

        // 7. Time (base: sec)
        new("sec", "sec (Second)", "Time", 1.0),
        new("min", "min (Minute)", "Time", 60.0),
        new("hr", "hr (Hour)", "Time", 3600.0),
        new("day", "day (Day)", "Time", 86400.0),

        // 8. Digital Storage (base: B; explicitly separates Decimal SI 10^3 and Binary IEC 2^10)
        new("B", "B (Byte)", "Digital Storage", 1.0),
        new("KB", "KB (Decimal 1,000 B)", "Digital Storage", 1_000.0),
        new("MB", "MB (Decimal 10⁶ B)", "Digital Storage", 1_000_000.0),
        new("GB", "GB (Decimal 10⁹ B)", "Digital Storage", 1_000_000_000.0),
        new("TB", "TB (Decimal 10¹² B)", "Digital Storage", 1_000_000_000_000.0),
        new("KiB", "KiB (Binary 1,024 B)", "Digital Storage", 1024.0),
        new("MiB", "MiB (Binary 1,024² B)", "Digital Storage", 1_048_576.0),
        new("GiB", "GiB (Binary 1,024³ B)", "Digital Storage", 1_073_741_824.0),
        new("TiB", "TiB (Binary 1,024⁴ B)", "Digital Storage", 1_099_511_627_776.0)
    };

    private static readonly Dictionary<string, string> UnitAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["celsius"] = "C", ["°c"] = "C",
        ["fahrenheit"] = "F", ["°f"] = "F",
        ["kelvin"] = "K",
        ["yard"] = "yd", ["yards"] = "yd",
        ["inch"] = "in", ["inches"] = "in",
        ["foot"] = "ft", ["feet"] = "ft",
        ["mile"] = "mi", ["miles"] = "mi",
        ["tonne"] = "t", ["tonnes"] = "t", ["metric ton"] = "t",
        ["ounce"] = "oz", ["ounces"] = "oz",
        ["pound"] = "lb", ["pounds"] = "lb", ["lbs"] = "lb",
        ["mps"] = "m/s", ["kmh"] = "km/h", ["kph"] = "km/h",
        ["ml"] = "mL", ["l"] = "L", ["gallon"] = "gal", ["gallons"] = "gal", ["cups"] = "cup",
        ["sqm"] = "m²", ["m2"] = "m²", ["m^2"] = "m²",
        ["sqkm"] = "km²", ["km2"] = "km²", ["km^2"] = "km²",
        ["sqft"] = "ft²", ["ft2"] = "ft²", ["ft^2"] = "ft²",
        ["acres"] = "acre",
        ["s"] = "sec", ["second"] = "sec", ["seconds"] = "sec",
        ["minute"] = "min", ["minutes"] = "min",
        ["h"] = "hr", ["hour"] = "hr", ["hours"] = "hr",
        ["days"] = "day",
        ["byte"] = "B", ["bytes"] = "B"
    };

    public static readonly IReadOnlyList<string> SupportedUnits = UnitDefinitions.Select(u => u.Code).ToList();

    public static IReadOnlyList<UnitDefinition> GetUnitsForCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return UnitDefinitions;
        return UnitDefinitions
            .Where(u => string.Equals(u.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static string? GetUnitCategory(string? unitCode)
    {
        var def = ResolveUnit(unitCode);
        return def?.Category;
    }

    private static UnitDefinition? ResolveUnit(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var clean = raw.Trim();
        if (UnitAliases.TryGetValue(clean, out var canonical))
            clean = canonical;

        return UnitDefinitions.FirstOrDefault(u => string.Equals(u.Code, clean, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryParseFlexibleDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var s = raw.Trim().Replace(" ", "");
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value))
            return true;

        s = StripThousandsSeparators(s);
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value))
            return true;

        if (s.Contains(',') && !s.Contains('.'))
        {
            var normalized = s.Replace(',', '.');
            if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value))
                return true;
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public static (bool Success, double Value, string Display) EvaluateMath(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return (false, 0, "Enter expression (e.g. (128 * 4) + sqrt(81))");

        try
        {
            var clean = NormalizeExpression(expression);
            int pos = 0;
            double val = ParseExpression(clean, ref pos);
            SkipWs(clean, ref pos);
            if (pos != clean.Length)
            {
                string remaining = clean[pos..].Trim();
                return (false, 0, $"Unexpected '{remaining}' at position {pos + 1}");
            }

            if (double.IsNaN(val) || double.IsInfinity(val))
                return (false, 0, "Math error (division by zero or out of range)");

            if (Math.Abs(val) < 1e-15)
                val = 0;

            return (true, val, FormatMathResult(val));
        }
        catch (MathEvalException ex)
        {
            return (false, 0, ex.Message);
        }
        catch
        {
            return (false, 0, "Invalid expression syntax");
        }
    }

    private static string FormatMathResult(double val)
    {
        double roundedInt = Math.Round(val);
        if (Math.Abs(val - roundedInt) < 1e-12 && Math.Abs(roundedInt) < 1e14)
            return roundedInt.ToString("0", CultureInfo.InvariantCulture);

        return val.ToString("G12", CultureInfo.InvariantCulture);
    }

    // "1,000", "1,000,000" and "1,00,000" are grouped digits; "2,5" and "0,125" are decimals.
    private static string StripThousandsSeparators(string s)
        => System.Text.RegularExpressions.Regex.Replace(
            s, @"(?<![\d.,])[1-9]\d{0,2}(?:,\d{2,3})*,\d{3}(?![\d,])", m => m.Value.Replace(",", ""));

    private static string NormalizeExpression(string raw)
    {
        var s = raw.Trim()
            .Replace('×', '*')
            .Replace('✕', '*')
            .Replace('÷', '/')
            .Replace('−', '-')
            .Replace('–', '-')
            .Replace("π", "pi");

        // Support √81 or √(81) -> sqrt(81) / sqrt((81))
        if (s.Contains('√'))
        {
            s = System.Text.RegularExpressions.Regex.Replace(s, @"√\s*\(", "sqrt(");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"√\s*([0-9]+(?:[.,][0-9]+)?|pi|e)\b", "sqrt($1)");
        }

        // Convert decimal commas (e.g. "2,5 + 3") only when not inside multi-argument function calls like min(2, 5)
        bool hasMultiArgCall = System.Text.RegularExpressions.Regex.IsMatch(
            s,
            @"\b(?:min|max|round)\s*\(",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (!hasMultiArgCall)
        {
            s = StripThousandsSeparators(s);
            if (s.Contains(',') && !s.Contains('.'))
                s = s.Replace(',', '.');
        }

        return s;
    }

    public static (bool Success, double Result, string Formatted) ConvertUnit(double value, string fromUnit, string toUnit)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return (false, 0, "Invalid numeric input");

        var fromDef = ResolveUnit(fromUnit);
        var toDef = ResolveUnit(toUnit);

        if (fromDef is null || toDef is null)
            return (false, 0, "Unsupported unit");

        if (!string.Equals(fromDef.Category, toDef.Category, StringComparison.OrdinalIgnoreCase))
            return (false, 0, $"Cannot convert {fromDef.Code} ({fromDef.Category}) to {toDef.Code} ({toDef.Category})");

        if (fromDef.Category == "Temperature")
        {
            double celsius = fromDef.Code switch
            {
                "F" => (value - 32.0) * 5.0 / 9.0,
                "K" => value - 273.15,
                _ => value
            };
            double outVal = toDef.Code switch
            {
                "F" => (celsius * 9.0 / 5.0) + 32.0,
                "K" => celsius + 273.15,
                _ => celsius
            };
            string sym = toDef.Code == "K" ? " K" : $" °{toDef.Code}";
            return (true, outVal, $"{FormatUnitValue(outVal)}{sym}");
        }

        double res = (value * fromDef.FactorToBase) / toDef.FactorToBase;
        return (true, res, $"{FormatUnitValue(res)} {toDef.Code}");
    }

    private static string FormatUnitValue(double val)
    {
        if (Math.Abs(val) >= 1e9 || (val != 0 && Math.Abs(val) < 1e-6))
            return val.ToString("G8", CultureInfo.InvariantCulture);
        return val.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public static (bool Success, bool[,] Matrix, int Version, int ByteCount, string StatusText) TryGenerateQrMatrix(string? payload)
    {
        var clean = payload ?? string.Empty;
        if (string.IsNullOrWhiteSpace(clean))
            return (false, new bool[0, 0], 0, 0, "Enter text or a URL to encode");

        var bytes = Encoding.UTF8.GetBytes(clean);
        if (bytes.Length > 106)
            return (false, new bool[0, 0], 0, bytes.Length, $"Too long ({bytes.Length}/106 UTF-8 bytes max for V1–V6 M)");

        var (matrix, version) = QrCodeEncoder.EncodeByteModeLevelM(bytes);
        return (true, matrix, version, bytes.Length, $"ISO QR V{version} · ECC-M · {bytes.Length}/106 B");
    }

    public static bool[,] BuildOfflineCodeMatrix(string payload)
    {
        var (ok, matrix, _, _, _) = TryGenerateQrMatrix(string.IsNullOrWhiteSpace(payload) ? "NOTCH" : payload);
        return ok ? matrix : new bool[21, 21];
    }

    public static string QrMatrixToSvg(bool[,] matrix, int modulePx = 6, int quietModules = 4)
    {
        int n = matrix.GetLength(0);
        if (n <= 0) return string.Empty;

        int totalPx = (n + (quietModules * 2)) * modulePx;
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {totalPx} {totalPx}\" width=\"{totalPx}\" height=\"{totalPx}\" shape-rendering=\"crispEdges\">");
        sb.Append($"<rect width=\"{totalPx}\" height=\"{totalPx}\" fill=\"#FFFFFF\"/>");
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (!matrix[r, c]) continue;
                int x = (c + quietModules) * modulePx;
                int y = (r + quietModules) * modulePx;
                sb.Append($"<rect x=\"{x}\" y=\"{y}\" width=\"{modulePx}\" height=\"{modulePx}\" fill=\"#000000\"/>");
            }
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    private sealed class MathEvalException : Exception
    {
        public MathEvalException(string message) : base(message) { }
    }

    private static double ParseExpression(string s, ref int pos)
    {
        double left = ParseTerm(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) break;
            char op = s[pos];
            if (op is not ('+' or '-')) break;
            pos++;
            double right = ParseTerm(s, ref pos);
            left = op == '+' ? left + right : left - right;
        }
        return left;
    }

    private static double ParseTerm(string s, ref int pos)
    {
        double left = ParsePower(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) break;
            char op = s[pos];
            if (op is '*' or '/')
            {
                pos++;
                double right = ParsePower(s, ref pos);
                if (op == '/' && right == 0)
                    throw new MathEvalException("Division by zero");
                left = op == '*' ? left * right : left / right;
                continue;
            }

            if (op == '%')
            {
                // Modulo only if '%' is followed by a primary expression (not ')' / end / another binary operator)
                int look = pos + 1;
                SkipWs(s, ref look);
                if (look < s.Length && IsFactorStart(s[look]))
                {
                    pos++;
                    double right = ParsePower(s, ref pos);
                    if (right == 0)
                        throw new MathEvalException("Modulo by zero");
                    left %= right;
                    continue;
                }
                break;
            }

            // Support implicit multiplication: 2(3), (2)(3), 2pi, 2sqrt(9)
            if (op == '(' || char.IsLetter(op))
            {
                double right = ParsePower(s, ref pos);
                left *= right;
                continue;
            }

            break;
        }
        return left;
    }

    private static double ParsePower(string s, ref int pos)
    {
        double baseVal = ParsePostfix(s, ref pos);
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == '^')
        {
            pos++;
            double exp = ParsePower(s, ref pos);
            double res = Math.Pow(baseVal, exp);
            if (double.IsNaN(res) || double.IsInfinity(res))
                throw new MathEvalException("Power result is undefined or out of range");
            return res;
        }
        return baseVal;
    }

    private static double ParsePostfix(string s, ref int pos)
    {
        double val = ParseFactor(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '%')
            {
                // Treat '%' as postfix percent (x * 0.01) unless followed by another factor start (binary modulo)
                int look = pos + 1;
                SkipWs(s, ref look);
                if (look >= s.Length || !IsFactorStart(s[look]))
                {
                    pos++;
                    val *= 0.01;
                    continue;
                }
            }
            break;
        }
        return val;
    }

    private static bool IsFactorStart(char ch)
        => char.IsDigit(ch) || ch == '.' || ch == '(' || ch == '+' || ch == '-' || char.IsLetter(ch);

    private static double ParseFactor(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos >= s.Length)
            throw new MathEvalException("Incomplete expression");

        if (s[pos] == '-') { pos++; return -ParseFactor(s, ref pos); }
        if (s[pos] == '+') { pos++; return ParseFactor(s, ref pos); }

        if (s[pos] == '(')
        {
            pos++;
            double inner = ParseExpression(s, ref pos);
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != ')')
                throw new MathEvalException("Missing closing parenthesis ')'");
            pos++;
            return inner;
        }

        if (char.IsLetter(s[pos]))
        {
            int identStart = pos;
            while (pos < s.Length && (char.IsLetterOrDigit(s[pos]) || s[pos] == '_'))
                pos++;
            string ident = s[identStart..pos].ToLowerInvariant();
            SkipWs(s, ref pos);

            if (pos < s.Length && s[pos] == '(')
            {
                pos++;
                var args = new List<double>();
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] != ')')
                {
                    while (true)
                    {
                        args.Add(ParseExpression(s, ref pos));
                        SkipWs(s, ref pos);
                        if (pos < s.Length && s[pos] == ',')
                        {
                            pos++;
                            continue;
                        }
                        break;
                    }
                }
                SkipWs(s, ref pos);
                if (pos >= s.Length || s[pos] != ')')
                    throw new MathEvalException($"Missing closing ')' for {ident}(...)");
                pos++;
                return EvaluateFunction(ident, args);
            }

            return ident switch
            {
                "pi" => Math.PI,
                "e" => Math.E,
                "tau" => Math.Tau,
                _ => throw new MathEvalException($"Unknown symbol '{s[identStart..pos]}'")
            };
        }

        int start = pos;
        bool seenDot = false;
        while (pos < s.Length && (char.IsDigit(s[pos]) || (s[pos] == '.' && !seenDot)))
        {
            if (s[pos] == '.') seenDot = true;
            pos++;
        }

        if (pos == start)
            throw new MathEvalException($"Expected number near '{s[pos]}'");

        // Scientific notation e.g. 1.5e-3
        if (pos < s.Length && (s[pos] == 'e' || s[pos] == 'E'))
        {
            int expPos = pos + 1;
            if (expPos < s.Length && (s[expPos] == '+' || s[expPos] == '-')) expPos++;
            if (expPos < s.Length && char.IsDigit(s[expPos]))
            {
                pos = expPos;
                while (pos < s.Length && char.IsDigit(s[pos])) pos++;
            }
        }

        if (!double.TryParse(s[start..pos], NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
            throw new MathEvalException($"Invalid number '{s[start..pos]}'");

        return num;
    }

    private static double EvaluateFunction(string name, IReadOnlyList<double> args)
    {
        double RequireOne()
        {
            if (args.Count != 1)
                throw new MathEvalException($"{name}() expects 1 argument");
            return args[0];
        }

        switch (name)
        {
            case "sqrt":
            {
                double x = RequireOne();
                if (x < 0) throw new MathEvalException("Square root of negative number");
                return Math.Sqrt(x);
            }
            case "cbrt":
                return Math.Cbrt(RequireOne());
            case "abs":
                return Math.Abs(RequireOne());
            case "sinr":
                return Math.Sin(RequireOne());
            case "cosr":
                return Math.Cos(RequireOne());
            case "tanr":
                return Math.Tan(RequireOne());
            case "sin":
                return Math.Sin(RequireOne() * Math.PI / 180.0);
            case "cos":
                return Math.Cos(RequireOne() * Math.PI / 180.0);
            case "tan":
                return Math.Tan(RequireOne() * Math.PI / 180.0);
            case "sind":
                return Math.Sin(RequireOne() * Math.PI / 180.0);
            case "cosd":
                return Math.Cos(RequireOne() * Math.PI / 180.0);
            case "tand":
                return Math.Tan(RequireOne() * Math.PI / 180.0);
            case "asin":
            {
                double x = RequireOne();
                if (x is < -1 or > 1) throw new MathEvalException("asin() input must be between -1 and 1");
                return Math.Asin(x) * 180.0 / Math.PI;
            }
            case "acos":
            {
                double x = RequireOne();
                if (x is < -1 or > 1) throw new MathEvalException("acos() input must be between -1 and 1");
                return Math.Acos(x) * 180.0 / Math.PI;
            }
            case "atan":
                return Math.Atan(RequireOne()) * 180.0 / Math.PI;
            case "ln":
            {
                double x = RequireOne();
                if (x <= 0) throw new MathEvalException("ln() requires a positive number");
                return Math.Log(x);
            }
            case "log":
            case "log10":
            {
                double x = RequireOne();
                if (x <= 0) throw new MathEvalException($"{name}() requires a positive number");
                return Math.Log10(x);
            }
            case "log2":
            {
                double x = RequireOne();
                if (x <= 0) throw new MathEvalException("log2() requires a positive number");
                return Math.Log2(x);
            }
            case "exp":
                return Math.Exp(RequireOne());
            case "floor":
                return Math.Floor(RequireOne());
            case "ceil":
            case "ceiling":
                return Math.Ceiling(RequireOne());
            case "round":
                return args.Count switch
                {
                    1 => Math.Round(args[0], MidpointRounding.AwayFromZero),
                    2 => Math.Round(args[0], Math.Clamp((int)args[1], 0, 12), MidpointRounding.AwayFromZero),
                    _ => throw new MathEvalException("round() expects 1 or 2 arguments")
                };
            case "min":
                if (args.Count == 0) throw new MathEvalException("min() requires at least 1 argument");
                return args.Min();
            case "max":
                if (args.Count == 0) throw new MathEvalException("max() requires at least 1 argument");
                return args.Max();
            default:
                throw new MathEvalException($"Unknown function '{name}()'");
        }
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }
}

/// <summary>
/// Standards-compliant ISO/IEC 18004 Byte-mode QR Code encoder for Versions 1–6 (Error Correction Level M).
/// Includes GF(256) Reed-Solomon generator polynomials, zigzag bit placement, alignment patterns,
/// all 8 mask penalty evaluations, and BCH(15,5) format bits.
/// </summary>
internal static class QrCodeEncoder
{
    private readonly record struct VersionSpec(int Version, int DataCodewords, int EcPerBlock, int NumBlocks, int[] AlignmentCenters);

    private static readonly VersionSpec[] Specs =
    {
        new(1, 16, 10, 1, Array.Empty<int>()),
        new(2, 28, 16, 1, new[] { 6, 18 }),
        new(3, 44, 26, 1, new[] { 6, 22 }),
        new(4, 64, 18, 2, new[] { 6, 26 }),
        new(5, 86, 24, 2, new[] { 6, 30 }),
        new(6, 108, 16, 4, new[] { 6, 34 })
    };

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];

    static QrCodeEncoder()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            Exp[i] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++)
            Exp[i] = Exp[i - 255];
    }

    public static (bool[,] Matrix, int Version) EncodeByteModeLevelM(byte[] payload)
    {
        var spec = Specs.First(s => (payload.Length + 2) <= s.DataCodewords);
        int size = 17 + (4 * spec.Version);

        // 1. Build bit stream: Mode 0100 (Byte), 8-bit length, payload, terminator, byte pad, 0xEC/0x11 padding
        var bits = new List<int>(spec.DataCodewords * 8);
        AppendBits(bits, 0b0100, 4);
        AppendBits(bits, payload.Length, 8);
        foreach (byte b in payload)
            AppendBits(bits, b, 8);

        int maxDataBits = spec.DataCodewords * 8;
        int terminator = Math.Min(4, maxDataBits - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0)
            bits.Add(0);

        byte[] padBytes = { 0xEC, 0x11 };
        int padIdx = 0;
        while (bits.Count < maxDataBits)
        {
            AppendBits(bits, padBytes[padIdx % 2], 8);
            padIdx++;
        }

        byte[] dataCw = new byte[spec.DataCodewords];
        for (int i = 0; i < dataCw.Length; i++)
        {
            byte val = 0;
            for (int b = 0; b < 8; b++)
                val = (byte)((val << 1) | bits[(i * 8) + b]);
            dataCw[i] = val;
        }

        // 2. Split into equal EC-M blocks & compute Reed-Solomon EC bytes (Versions 1-6 Level M all have uniform block sizes)
        int blockLen = spec.DataCodewords / spec.NumBlocks;
        var dataBlocks = new byte[spec.NumBlocks][];
        var ecBlocks = new byte[spec.NumBlocks][];
        var rsDivisor = BuildRsDivisor(spec.EcPerBlock);

        for (int blk = 0; blk < spec.NumBlocks; blk++)
        {
            dataBlocks[blk] = dataCw.AsSpan(blk * blockLen, blockLen).ToArray();
            ecBlocks[blk] = ComputeRsRemainder(dataBlocks[blk], rsDivisor);
        }

        // Interleave data codewords followed by EC codewords
        var allCodewords = new List<byte>(spec.DataCodewords + (spec.NumBlocks * spec.EcPerBlock));
        for (int col = 0; col < blockLen; col++)
            for (int blk = 0; blk < spec.NumBlocks; blk++)
                allCodewords.Add(dataBlocks[blk][col]);
        for (int col = 0; col < spec.EcPerBlock; col++)
            for (int blk = 0; blk < spec.NumBlocks; blk++)
                allCodewords.Add(ecBlocks[blk][col]);

        var allBits = new List<int>((allCodewords.Count * 8) + 7);
        foreach (byte cw in allCodewords)
            AppendBits(allBits, cw, 8);
        // Remainder bits (V2..V6 have 7 remainder bits; V1 has 0)
        int remBits = spec.Version == 1 ? 0 : 7;
        for (int r = 0; r < remBits; r++)
            allBits.Add(0);

        // 3. Draw function patterns & reserve format bits
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];
        DrawFunctionPatterns(modules, isFunction, spec);

        // 4. Zig-zag codeword placement skipping vertical timing column 6
        int bitCursor = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? (size - 1 - vert) : vert;
                    if (!isFunction[y, x] && bitCursor < allBits.Count)
                    {
                        modules[y, x] = allBits[bitCursor] == 1;
                        bitCursor++;
                    }
                }
            }
        }

        // 5. Evaluate all 8 ISO masks, select lowest penalty score, apply winning mask + format info
        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            var cand = (bool[,])modules.Clone();
            ApplyMask(cand, isFunction, mask);
            WriteFormatBits(cand, isFunction, mask);
            int p = ComputePenaltyScore(cand);
            if (p < bestPenalty)
            {
                bestPenalty = p;
                bestMask = mask;
            }
        }

        ApplyMask(modules, isFunction, bestMask);
        WriteFormatBits(modules, isFunction, bestMask);
        return (modules, spec.Version);
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
    {
        int size = modules.GetLength(0);

        // Finder patterns + 1px white separators
        void PlaceFinder(int top, int left)
        {
            for (int dy = -1; dy <= 7; dy++)
            for (int dx = -1; dx <= 7; dx++)
            {
                int y = top + dy;
                int x = left + dx;
                if (y < 0 || y >= size || x < 0 || x >= size) continue;
                int dist = Math.Max(Math.Abs(dy - 3), Math.Abs(dx - 3));
                modules[y, x] = dist != 2 && dist != 4;
                isFunction[y, x] = true;
            }
        }
        PlaceFinder(0, 0);
        PlaceFinder(0, size - 7);
        PlaceFinder(size - 7, 0);

        // Timing strips
        for (int i = 8; i < size - 8; i++)
        {
            modules[6, i] = (i & 1) == 0;
            modules[i, 6] = (i & 1) == 0;
            isFunction[6, i] = true;
            isFunction[i, 6] = true;
        }

        // Alignment patterns (Versions 2..6)
        foreach (int cy in spec.AlignmentCenters)
        foreach (int cx in spec.AlignmentCenters)
        {
            if (isFunction[cy, cx]) continue;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int dist = Math.Max(Math.Abs(dy), Math.Abs(dx));
                modules[cy + dy, cx + dx] = dist != 1;
                isFunction[cy + dy, cx + dx] = true;
            }
        }

        // Reserve format info & dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6) { isFunction[8, i] = true; isFunction[i, 8] = true; }
        }
        for (int i = size - 8; i < size; i++)
            isFunction[8, i] = true;
        for (int i = size - 7; i < size; i++)
            isFunction[i, 8] = true;
        modules[size - 8, 8] = true;
        isFunction[size - 8, 8] = true;
    }

    private static void WriteFormatBits(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);
        // EC Level M = 0b00
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        int formatBits = ((data << 10) | rem) ^ 0x5412;

        bool Bit(int i) => ((formatBits >> i) & 1) == 1;

        for (int i = 0; i <= 5; i++) modules[8, i] = Bit(i);
        modules[8, 7] = Bit(6);
        modules[8, 8] = Bit(7);
        modules[7, 8] = Bit(8);
        for (int i = 9; i < 15; i++) modules[14 - i, 8] = Bit(i);

        for (int i = 0; i < 8; i++) modules[8, size - 1 - i] = Bit(i);
        for (int i = 8; i < 15; i++) modules[size - 15 + i, 8] = Bit(i);
        modules[size - 8, 8] = true;
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
    {
        int n = modules.GetLength(0);
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            if (isFunction[y, x]) continue;
            bool invert = mask switch
            {
                0 => (y + x) % 2 == 0,
                1 => y % 2 == 0,
                2 => x % 3 == 0,
                3 => (y + x) % 3 == 0,
                4 => ((y / 2) + (x / 3)) % 2 == 0,
                5 => ((y * x) % 2 + (y * x) % 3) == 0,
                6 => (((y * x) % 2 + (y * x) % 3) % 2) == 0,
                _ => (((y + x) % 2 + (y * x) % 3) % 2) == 0
            };
            if (invert) modules[y, x] = !modules[y, x];
        }
    }

    private static int ComputePenaltyScore(bool[,] m)
    {
        int n = m.GetLength(0);
        int score = 0;

        // N1: 5+ same-colored consecutive modules
        for (int y = 0; y < n; y++)
        {
            int runRow = 1, runCol = 1;
            for (int x = 1; x < n; x++)
            {
                runRow = m[y, x] == m[y, x - 1] ? runRow + 1 : 1;
                if (runRow == 5) score += 3;
                else if (runRow > 5) score += 1;

                runCol = m[x, y] == m[x - 1, y] ? runCol + 1 : 1;
                if (runCol == 5) score += 3;
                else if (runCol > 5) score += 1;
            }
        }

        // N2: 2x2 solid blocks
        for (int y = 0; y < n - 1; y++)
        for (int x = 0; x < n - 1; x++)
        {
            bool c = m[y, x];
            if (m[y, x + 1] == c && m[y + 1, x] == c && m[y + 1, x + 1] == c)
                score += 3;
        }

        // N4: dark ratio deviation from 50%
        int dark = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (m[y, x]) dark++;
        int pct = dark * 100 / (n * n);
        score += Math.Abs(pct - 50) / 5 * 10;
        return score;
    }

    private static byte[] BuildRsDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = GfMul(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = GfMul(root, 0x02);
        }
        return result;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] divisor)
    {
        var rem = new byte[divisor.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (int i = 0; i < divisor.Length; i++)
                rem[i] ^= GfMul(divisor[i], factor);
        }
        return rem;
    }

    private static byte GfMul(byte a, byte b) => (a == 0 || b == 0) ? (byte)0 : Exp[Log[a] + Log[b]];

    private static void AppendBits(List<int> list, int val, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            list.Add((val >> i) & 1);
    }
}

public sealed class FileDropService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly List<DroppedFileItem> _recent = new();
    private readonly string _storePath;
    private readonly object _sync = new();

    public FileDropService(string? customStorePath = null)
    {
        _storePath = string.IsNullOrWhiteSpace(customStorePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "filedrop-history.json")
            : customStorePath;
        LoadInternal();
    }

    public IReadOnlyList<DroppedFileItem> GetRecent()
    {
        lock (_sync)
        {
            _recent.RemoveAll(r => r.IsDirectory ? !Directory.Exists(r.FullPath) : !File.Exists(r.FullPath));
            return _recent.ToList();
        }
    }

    public IReadOnlyList<DroppedFileItem> AddDroppedPaths(IEnumerable<string> paths)
    {
        var added = new List<DroppedFileItem>();
        lock (_sync)
        {
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var full = Path.GetFullPath(raw);
                bool isDir = Directory.Exists(full);
                if (!isDir && !File.Exists(full)) continue;
                long size = isDir ? 0 : new FileInfo(full).Length;
                var item = new DroppedFileItem(full, Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)), size, isDir, DateTimeOffset.UtcNow);
                _recent.RemoveAll(r => string.Equals(r.FullPath, full, StringComparison.OrdinalIgnoreCase));
                _recent.Insert(0, item);
                added.Add(item);
            }
            if (_recent.Count > 12)
                _recent.RemoveRange(12, _recent.Count - 12);
            SaveInternalLocked();
        }
        return added;
    }

    public bool RemoveDroppedPath(string fullPath)
    {
        lock (_sync)
        {
            bool removed = _recent.RemoveAll(r => string.Equals(r.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveInternalLocked();
            return removed;
        }
    }

    public (bool Success, string Message) CopyOrMoveFile(string sourcePath, string destinationDirectory, bool move, bool confirmedOverwrite = false)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return (false, "No item selected.");
        if (!Directory.Exists(destinationDirectory))
            return (false, "Destination folder does not exist.");

        string srcFull = Path.GetFullPath(sourcePath).TrimEnd(Path.DirectorySeparatorChar);
        string destDirFull = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar);

        if (Directory.Exists(srcFull))
        {
            string targetDir = Path.Combine(destDirFull, Path.GetFileName(srcFull));
            if (targetDir.Equals(srcFull, StringComparison.OrdinalIgnoreCase) ||
                destDirFull.StartsWith(srcFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "Cannot copy/move a folder into itself or a subfolder.");
            }
            if (Directory.Exists(targetDir) && !confirmedOverwrite)
                return (false, $"Folder '{Path.GetFileName(srcFull)}' already exists at destination (confirmation required).");

            try
            {
                CopyDirectoryRecursive(srcFull, targetDir, overwrite: confirmedOverwrite);
                if (move)
                {
                    Directory.Delete(srcFull, recursive: true);
                    UpdateMovedItemPath(srcFull, targetDir, isDirectory: true);
                }
                return (true, $"{(move ? "Moved" : "Copied")} folder to {destinationDirectory}");
            }
            catch (Exception ex)
            {
                return (false, $"Folder transfer failed: {ex.Message}");
            }
        }

        if (!File.Exists(srcFull))
            return (false, "Source file no longer exists.");

        var destPath = Path.Combine(destDirFull, Path.GetFileName(srcFull));
        if (srcFull.Equals(destPath, StringComparison.OrdinalIgnoreCase))
            return (false, "File is already inside that destination folder.");
        if (File.Exists(destPath) && !confirmedOverwrite)
            return (false, $"'{Path.GetFileName(destPath)}' already exists at destination (confirmation required).");

        try
        {
            if (move)
            {
                File.Move(srcFull, destPath, overwrite: confirmedOverwrite);
                UpdateMovedItemPath(srcFull, destPath, isDirectory: false);
            }
            else
            {
                File.Copy(srcFull, destPath, overwrite: confirmedOverwrite);
            }
            return (true, $"{(move ? "Moved" : "Copied")} to {destinationDirectory}");
        }
        catch (Exception ex)
        {
            return (false, $"Transfer failed: {ex.Message}");
        }
    }

    public (bool Success, string ZipPath, string Message) CreateZipArchive(IEnumerable<string> sourcePaths, string destinationZipPath)
    {
        var validPaths = sourcePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validPaths.Count == 0)
            return (false, string.Empty, "No valid files or folders selected to compress.");

        try
        {
            var outDir = Path.GetDirectoryName(destinationZipPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            if (File.Exists(destinationZipPath))
                destinationZipPath = Path.Combine(
                    outDir ?? ".",
                    $"{Path.GetFileNameWithoutExtension(destinationZipPath)}-{DateTime.Now:HHmmss}.zip");

            int entryCount = 0;
            using (var archive = ZipFile.Open(destinationZipPath, ZipArchiveMode.Create))
            {
                foreach (var src in validPaths)
                {
                    if (File.Exists(src))
                    {
                        archive.CreateEntryFromFile(src, Path.GetFileName(src), CompressionLevel.Optimal);
                        entryCount++;
                    }
                    else if (Directory.Exists(src))
                    {
                        string rootFolderName = Path.GetFileName(src.TrimEnd(Path.DirectorySeparatorChar));
                        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
                        {
                            string rel = Path.GetRelativePath(src, file).Replace('\\', '/');
                            archive.CreateEntryFromFile(file, $"{rootFolderName}/{rel}", CompressionLevel.Optimal);
                            entryCount++;
                        }
                    }
                }
            }

            if (entryCount == 0)
            {
                try { File.Delete(destinationZipPath); } catch { }
                return (false, string.Empty, "Selected folder contains no files to archive.");
            }

            return (true, destinationZipPath, $"Created {Path.GetFileName(destinationZipPath)} ({entryCount} file(s))");
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"Archive failed: {ex.Message}");
        }
    }

    private void UpdateMovedItemPath(string oldPath, string newPath, bool isDirectory)
    {
        lock (_sync)
        {
            int idx = _recent.FindIndex(r => string.Equals(r.FullPath, oldPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                long sz = isDirectory ? 0 : (File.Exists(newPath) ? new FileInfo(newPath).Length : _recent[idx].SizeBytes);
                _recent[idx] = new DroppedFileItem(newPath, Path.GetFileName(newPath), sz, isDirectory, DateTimeOffset.UtcNow);
                SaveInternalLocked();
            }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, bool overwrite)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: overwrite);
        }
        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(targetDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub, overwrite);
        }
    }

    private void LoadInternal()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                var loaded = JsonSerializer.Deserialize<List<DroppedFileItem>>(File.ReadAllText(_storePath), JsonOptions);
                if (loaded is not null)
                {
                    _recent.Clear();
                    foreach (var item in loaded)
                    {
                        if (item.IsDirectory ? Directory.Exists(item.FullPath) : File.Exists(item.FullPath))
                            _recent.Add(item);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"FileDrop history load skipped: {ex.Message}");
        }
    }

    private void SaveInternalLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _storePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_recent, JsonOptions));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"FileDrop history save failed: {ex.Message}");
        }
    }
}
