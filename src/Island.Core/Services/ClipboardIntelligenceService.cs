using System.Text.Json;
using System.Text.RegularExpressions;
using Island.Core.Intelligence;

namespace Island.Core.Services;

/// <summary>
/// Privacy-first Smart Clipboard classifier and in-memory preview buffer.
/// Strict defaults: opt-in only, prominent pause support, zero network transmission,
/// zero disk persistence, and automatic secret/token blocking.
/// </summary>
public sealed class ClipboardIntelligenceService
{
    private readonly object _sync = new();
    private readonly List<ClipboardPreviewEntry> _entries = new();
    private string _lastHash = string.Empty;

    public event EventHandler<ClipboardPreviewEntry>? EntryCaptured;
    public event EventHandler? HistoryChanged;

    public bool IsEnabled { get; set; } = false;
    public bool IsPaused { get; set; } = false;

    private static readonly Regex[] SecretPatterns =
    {
        new(@"\bsk-[A-Za-z0-9_-]{16,}\b", RegexOptions.Compiled),
        new(@"\b(?:ghp|gho|ghu|ghs)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled),
        new(@"\bgithub_pat_[A-Za-z0-9_]{20,}\b", RegexOptions.Compiled),
        new(@"\bAIza[0-9A-Za-z\-_]{20,}\b", RegexOptions.Compiled),
        new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled),
        new(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled),
        new(@"-----BEGIN\s+(?:RSA\s+|EC\s+|OPENSSH\s+)?PRIVATE\s+KEY-----", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:Authorization:\s*Bearer\s+|api[_-]?key\s*[:=]\s*|password\s*[:=]\s*|client[_-]?secret\s*[:=]\s*)\S{6,}", RegexOptions.Compiled | RegexOptions.IgnoreCase)
    };

    public ClipboardPreviewEntry? IngestText(string? rawText)
    {
        if (!IsEnabled || IsPaused || string.IsNullOrWhiteSpace(rawText))
            return null;

        var trimmed = rawText.Trim();
        var signature = $"{trimmed.Length}:{trimmed.GetHashCode()}";
        lock (_sync)
        {
            if (signature == _lastHash && _entries.Count > 0)
                return null;
            _lastHash = signature;
        }

        if (ContainsSensitiveSecret(trimmed))
        {
            // Never store raw secret content anywhere. Record only a sanitized privacy guard note.
            var guarded = new ClipboardPreviewEntry
            {
                Kind = ClipboardContentKind.Text,
                Title = "Sensitive content protected",
                PreviewText = "Clipboard item omitted (detected token, key, or credential pattern).",
                SecondaryNote = "Privacy guard active",
                DetectedLanguageOrFormat = "Redacted",
                WasRedactedForPrivacy = true,
                LineCount = trimmed.Split('\n').Length,
                CharacterCount = trimmed.Length,
                CapturedAtUtc = DateTimeOffset.UtcNow
            };
            StoreEntry(guarded);
            return guarded;
        }

        var classified = ClassifyTextLocally(trimmed);
        StoreEntry(classified);
        return classified;
    }

    public ClipboardPreviewEntry? IngestImageMetadata(int width, int height, string? sourceDescription = null)
    {
        if (!IsEnabled || IsPaused || width <= 0 || height <= 0)
            return null;

        var entry = new ClipboardPreviewEntry
        {
            Kind = ClipboardContentKind.Image,
            Title = $"Image ({width}×{height})",
            PreviewText = string.IsNullOrWhiteSpace(sourceDescription) ? "Clipboard bitmap" : sourceDescription,
            SecondaryNote = $"{width} × {height} px",
            DetectedLanguageOrFormat = "Bitmap",
            ImageWidth = width,
            ImageHeight = height,
            CapturedAtUtc = DateTimeOffset.UtcNow
        };
        StoreEntry(entry);
        return entry;
    }

    public IReadOnlyList<ClipboardPreviewEntry> GetRecentEntries(int limit = 15)
    {
        lock (_sync)
        {
            return _entries.Take(Math.Max(1, limit)).ToList();
        }
    }

    public ClipboardPreviewEntry? GetLatestEntry()
    {
        lock (_sync) return _entries.FirstOrDefault();
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            _entries.Clear();
            _lastHash = string.Empty;
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public static bool ContainsSensitiveSecret(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (var pattern in SecretPatterns)
        {
            if (pattern.IsMatch(text))
                return true;
        }

        return false;
    }

    public static ClipboardPreviewEntry ClassifyTextLocally(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        int lineCount = lines.Length;
        var singleLine = text.Trim();

        // 1. URL
        if (lineCount == 1 &&
            Uri.TryCreate(singleLine, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return new ClipboardPreviewEntry
            {
                Kind = ClipboardContentKind.Url,
                Title = uri.Host,
                PreviewText = Truncate(singleLine, 220),
                SecondaryNote = string.IsNullOrWhiteSpace(uri.AbsolutePath) || uri.AbsolutePath == "/" ? "Web link" : Truncate(uri.AbsolutePath, 60),
                DetectedLanguageOrFormat = "URL",
                LineCount = lineCount,
                CharacterCount = text.Length
            };
        }

        // 2. Structured Data (JSON)
        if ((singleLine.StartsWith("{") && singleLine.EndsWith("}")) ||
            (singleLine.StartsWith("[") && singleLine.EndsWith("]")))
        {
            try
            {
                using var doc = JsonDocument.Parse(singleLine);
                string kindDesc = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? $"JSON Array ({doc.RootElement.GetArrayLength()} items)"
                    : $"JSON Object ({doc.RootElement.EnumerateObject().Count()} keys)";

                return new ClipboardPreviewEntry
                {
                    Kind = ClipboardContentKind.StructuredData,
                    Title = kindDesc,
                    PreviewText = Truncate(singleLine, 320),
                    SecondaryNote = $"{lineCount} lines · {text.Length} chars",
                    DetectedLanguageOrFormat = "JSON",
                    LineCount = lineCount,
                    CharacterCount = text.Length
                };
            }
            catch
            {
                // Not valid JSON; continue classification.
            }
        }

        // 3. Error / Stack Trace
        if (Regex.IsMatch(text, @"\b(Exception|Traceback|at\s+[\w\.]+\(|error\s+CS\d+|TypeError:|ReferenceError:|NullReferenceException|fatal:)\b", RegexOptions.IgnoreCase))
        {
            string firstMeaningful = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "Error snippet";
            return new ClipboardPreviewEntry
            {
                Kind = ClipboardContentKind.ErrorMessage,
                Title = Truncate(firstMeaningful, 72),
                PreviewText = Truncate(text, 340),
                SecondaryNote = $"Error / trace · {lineCount} lines (local heuristic)",
                DetectedLanguageOrFormat = "Error",
                LineCount = lineCount,
                CharacterCount = text.Length
            };
        }

        // 4. Table (tab-separated or consistent CSV >= 2 lines)
        if (lineCount >= 2 && lines.Take(4).All(l => l.Contains('\t')))
        {
            int cols = lines[0].Split('\t').Length;
            if (cols >= 2)
            {
                return new ClipboardPreviewEntry
                {
                    Kind = ClipboardContentKind.Table,
                    Title = $"Table ({lineCount} rows × {cols} cols)",
                    PreviewText = Truncate(text, 300),
                    SecondaryNote = "Tab-delimited data",
                    DetectedLanguageOrFormat = "TSV",
                    LineCount = lineCount,
                    CharacterCount = text.Length
                };
            }
        }

        // 5. Code detection
        string detectedLang = DetectCodeLanguage(text);
        if (!string.IsNullOrEmpty(detectedLang))
        {
            string headline = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? $"{detectedLang} snippet";
            return new ClipboardPreviewEntry
            {
                Kind = ClipboardContentKind.Code,
                Title = $"{detectedLang} · {Truncate(headline, 48)}",
                PreviewText = Truncate(text, 340),
                SecondaryNote = $"{lineCount} lines · {text.Length} chars",
                DetectedLanguageOrFormat = detectedLang,
                LineCount = lineCount,
                CharacterCount = text.Length
            };
        }

        // 6. Plain text + concise local summary cue
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        string summaryNote = words > 24
            ? $"~{words} words · {lineCount} lines · Local preview"
            : $"{words} words · Plain text";

        return new ClipboardPreviewEntry
        {
            Kind = ClipboardContentKind.Text,
            Title = Truncate(lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "Text clip", 64),
            PreviewText = Truncate(text, 340),
            SecondaryNote = summaryNote,
            DetectedLanguageOrFormat = "Plain Text",
            LineCount = lineCount,
            CharacterCount = text.Length
        };
    }

    public static string SummarizeTextLocally(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Nothing selected.";

        if (ContainsSensitiveSecret(text))
            return "Cannot summarize sensitive token/credential text.";

        var sentences = Regex.Split(text.Trim(), @"(?<=[\.!\?])\s+")
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();

        if (sentences.Length <= 2)
            return Truncate(text.Trim(), 240);

        return Truncate($"{sentences[0]} {sentences[1]}", 260);
    }

    private static string DetectCodeLanguage(string text)
    {
        if (Regex.IsMatch(text, @"\b(namespace\s+\w+|public\s+(?:sealed\s+|static\s+)?class\s+|async\s+Task<|=>\s*\{)\b"))
            return "C#";
        if (Regex.IsMatch(text, @"(^\s*def\s+\w+\(|^\s*import\s+\w+|^\s*from\s+\w+\s+import\s+)", RegexOptions.Multiline))
            return "Python";
        if (Regex.IsMatch(text, @"\b(const\s+\w+\s*=|interface\s+\w+\s*\{|export\s+(?:default\s+|function\s+|const\s+))\b"))
            return "TypeScript/JS";
        if (Regex.IsMatch(text, @"\b(SELECT\s+.+\s+FROM\s+|CREATE\s+TABLE\s+|INSERT\s+INTO\s+)\b", RegexOptions.IgnoreCase))
            return "SQL";
        if (Regex.IsMatch(text, @"\b(dotnet\s+build|git\s+commit|docker\s+run|Get-Process|Set-Location)\b", RegexOptions.IgnoreCase))
            return "Shell";

        return string.Empty;
    }

    private void StoreEntry(ClipboardPreviewEntry entry)
    {
        lock (_sync)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > 15)
                _entries.RemoveRange(15, _entries.Count - 15);
        }
        EntryCaptured?.Invoke(this, entry);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
