using System.IO.Compression;
using System.Text;
using Island.Core.Services;

namespace Island.Core.Utilities;

public sealed record DroppedFileItem(
    string FullPath,
    string FileName,
    long SizeBytes,
    bool IsDirectory,
    DateTimeOffset DroppedUtc);

/// <summary>
/// Pure local Mini Tools math evaluator (safe recursive-descent parser), unit converter,
/// local QR-style deterministic matrix generator, plus File Drop safe file-operation service
/// enforcing explicit user confirmation before overwrite/move/destructive actions.
/// </summary>
public static class MiniToolsEngine
{
    public static (bool Success, double Value, string Display) EvaluateMath(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return (false, 0, "Enter expression (e.g. (128 * 4) / 2)");

        try
        {
            int pos = 0;
            var clean = expression.Trim();
            double val = ParseExpression(clean, ref pos);
            SkipWs(clean, ref pos);
            if (pos != clean.Length || double.IsNaN(val) || double.IsInfinity(val))
                return (false, 0, "Invalid syntax");
            return (true, val, val.ToString("G12"));
        }
        catch
        {
            return (false, 0, "Invalid expression");
        }
    }

    public static (bool Success, double Result, string Formatted) ConvertUnit(double value, string fromUnit, string toUnit)
    {
        var f = fromUnit.Trim().ToLowerInvariant();
        var t = toUnit.Trim().ToLowerInvariant();

        // Temperature
        if (f is "c" or "f" or "k" && t is "c" or "f" or "k")
        {
            double celsius = f switch { "f" => (value - 32) * 5.0 / 9.0, "k" => value - 273.15, _ => value };
            double outVal = t switch { "f" => (celsius * 9.0 / 5.0) + 32.0, "k" => celsius + 273.15, _ => celsius };
            return (true, outVal, $"{outVal:0.##} °{t.ToUpperInvariant()}");
        }

        // Factor-based tables (Length meters, Mass kg, Data bytes, Time seconds)
        var length = new Dictionary<string, double> { ["mm"] = 0.001, ["cm"] = 0.01, ["m"] = 1, ["km"] = 1000, ["in"] = 0.0254, ["ft"] = 0.3048, ["mi"] = 1609.344 };
        var mass = new Dictionary<string, double> { ["mg"] = 1e-6, ["g"] = 0.001, ["kg"] = 1, ["lb"] = 0.45359237, ["oz"] = 0.0283495 };
        var data = new Dictionary<string, double> { ["b"] = 1, ["kb"] = 1024, ["mb"] = 1048576, ["gb"] = 1073741824, ["tb"] = 1099511627776 };

        foreach (var table in new[] { length, mass, data })
        {
            if (table.TryGetValue(f, out double ff) && table.TryGetValue(t, out double tf))
            {
                double res = (value * ff) / tf;
                return (true, res, $"{res:0.####} {toUnit}");
            }
        }

        return (false, 0, "Incompatible units");
    }

    /// <summary>
    /// Generates an offline deterministic 21x21 QR-style 2D visual matrix (version-1 finder patterns +
    /// FNV-1a/CRC-seeded payload bit grid) locally with zero external web requests.
    /// </summary>
    public static bool[,] BuildOfflineCodeMatrix(string payload)
    {
        const int size = 21;
        var grid = new bool[size, size];
        PlaceFinder(grid, 0, 0);
        PlaceFinder(grid, size - 7, 0);
        PlaceFinder(grid, 0, size - 7);

        for (int i = 8; i < size - 8; i++)
        {
            grid[6, i] = (i % 2) == 0;
            grid[i, 6] = (i % 2) == 0;
        }

        var bytes = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(payload) ? "ISLAND" : payload);
        uint seed = 2166136261u;
        foreach (byte b in bytes)
            seed = (seed ^ b) * 16777619u;

        int bitIdx = 0;
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (IsReserved(r, c, size)) continue;
                byte b = bytes[bitIdx % bytes.Length];
                seed = (seed * 1664525u + 1013904223u) ^ b;
                grid[r, c] = ((seed >> 24) & 1) == 1;
                bitIdx++;
            }
        }
        return grid;
    }

    private static void PlaceFinder(bool[,] grid, int row, int col)
    {
        for (int r = 0; r < 7; r++)
        for (int c = 0; c < 7; c++)
        {
            bool border = r == 0 || r == 6 || c == 0 || c == 6;
            bool inner = r >= 2 && r <= 4 && c >= 2 && c <= 4;
            grid[row + r, col + c] = border || inner;
        }
    }

    private static bool IsReserved(int r, int c, int size)
        => (r < 8 && c < 8) || (r < 8 && c >= size - 8) || (r >= size - 8 && c < 8) || r == 6 || c == 6;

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
        double left = ParseFactor(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) break;
            char op = s[pos];
            if (op is not ('*' or '/' or '%')) break;
            pos++;
            double right = ParseFactor(s, ref pos);
            left = op switch
            {
                '*' => left * right,
                '/' => right == 0 ? double.NaN : left / right,
                _ => right == 0 ? double.NaN : left % right
            };
        }
        return left;
    }

    private static double ParseFactor(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == '-') { pos++; return -ParseFactor(s, ref pos); }
        if (pos < s.Length && s[pos] == '+') { pos++; return ParseFactor(s, ref pos); }
        if (pos < s.Length && s[pos] == '(')
        {
            pos++;
            double inner = ParseExpression(s, ref pos);
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') throw new FormatException();
            pos++;
            return inner;
        }
        int start = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        if (pos == start) throw new FormatException();
        return double.Parse(s[start..pos], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }
}

public sealed class FileDropService
{
    private readonly List<DroppedFileItem> _recent = new();
    private readonly object _sync = new();

    public IReadOnlyList<DroppedFileItem> GetRecent()
    {
        lock (_sync) return _recent.ToList();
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
                var item = new DroppedFileItem(full, Path.GetFileName(full), size, isDir, DateTimeOffset.UtcNow);
                _recent.RemoveAll(r => string.Equals(r.FullPath, full, StringComparison.OrdinalIgnoreCase));
                _recent.Insert(0, item);
                added.Add(item);
            }
            if (_recent.Count > 12)
                _recent.RemoveRange(12, _recent.Count - 12);
        }
        return added;
    }

    public (bool Success, string Message) CopyOrMoveFile(string sourceFile, string destinationDirectory, bool move, bool confirmedOverwrite = false)
    {
        if (!File.Exists(sourceFile))
            return (false, "Source file no longer exists.");
        if (!Directory.Exists(destinationDirectory))
            return (false, "Destination folder does not exist.");

        var destPath = Path.Combine(destinationDirectory, Path.GetFileName(sourceFile));
        if (File.Exists(destPath) && !confirmedOverwrite)
            return (false, $"'{Path.GetFileName(destPath)}' already exists at destination (confirmation required).");

        try
        {
            if (move)
                File.Move(sourceFile, destPath, overwrite: confirmedOverwrite);
            else
                File.Copy(sourceFile, destPath, overwrite: confirmedOverwrite);
            return (true, $"{(move ? "Moved" : "Copied")} to {destinationDirectory}");
        }
        catch (Exception ex)
        {
            return (false, $"Transfer failed: {ex.Message}");
        }
    }

    public (bool Success, string ZipPath, string Message) CreateZipArchive(IEnumerable<string> sourcePaths, string destinationZipPath)
    {
        var files = sourcePaths.Where(File.Exists).ToList();
        if (files.Count == 0)
            return (false, string.Empty, "No valid files selected to compress.");

        try
        {
            if (File.Exists(destinationZipPath))
                destinationZipPath = Path.Combine(
                    Path.GetDirectoryName(destinationZipPath) ?? ".",
                    $"{Path.GetFileNameWithoutExtension(destinationZipPath)}-{DateTime.Now:HHmmss}.zip");

            using var archive = ZipFile.Open(destinationZipPath, ZipArchiveMode.Create);
            foreach (var f in files)
                archive.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);
            return (true, destinationZipPath, $"Created {Path.GetFileName(destinationZipPath)} ({files.Count} file(s))");
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"Archive failed: {ex.Message}");
        }
    }
}
