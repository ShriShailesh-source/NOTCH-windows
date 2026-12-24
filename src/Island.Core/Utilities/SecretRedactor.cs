using System.Text.RegularExpressions;

namespace Island.Core.Utilities;

/// <summary>Single place that recognises secrets, so no screen or file has its own weaker list.</summary>
public static class SecretRedactor
{
    private const string Mask = "[redacted]";
    private const RegexOptions Opts = RegexOptions.Compiled | RegexOptions.IgnoreCase;

    // Each pattern may capture a "keep" group: the harmless prefix that stays visible.
    private static readonly Regex[] Patterns =
    {
        new(@"-----BEGIN\s+[A-Z ]*PRIVATE\s+KEY-----[\s\S]*", Opts),
        new(@"\bsk-[A-Za-z0-9_-]{16,}", Opts),
        new(@"\b(?:sk|rk|pk)_(?:live|test)_[A-Za-z0-9]{10,}", Opts),
        new(@"\bgh[pousr]_[A-Za-z0-9]{16,}", Opts),
        new(@"\bgithub_pat_[A-Za-z0-9_]{20,}", Opts),
        new(@"\bxox[abposr]-[A-Za-z0-9-]{10,}", Opts),
        new(@"\bAIza[0-9A-Za-z_-]{20,}", Opts),
        new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled),
        new(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{6,}", Opts),
        new(@"(?<keep>\b(?:Bearer|Basic)\s+)[A-Za-z0-9._~+/=-]{8,}", Opts),
        new(@"(?<keep>://)[^/\s:@""']+(?::[^/\s@""']*)?(?=@)", Opts),
        new(@"(?<keep>(?:password|passwd|pwd|secret|client[_-]?secret|api[_-]?key|access[_-]?token|token)(?:\s*[:=]\s*|\s+is\s+)[""']?)[^\s""']{4,}", Opts),
        new(@"(?<keep>--(?:password|token|secret|api-key)[\s=]+)\S+", Opts),
        new(@"(?<keep>\s(?:-u|--user)\s+[^\s:]+:)\S+", Opts),
    };

    private static readonly Regex OtpContext = new(@"\b(otp|code|passcode|verification|verify|pin|password)\b", Opts);
    private static readonly Regex OtpDigits = new(@"(?<![\d.,:/])(?:\d[ -]?){3,7}\d(?![\d.,:/])", RegexOptions.Compiled);

    public static bool ContainsSecret(string? text)
        => !string.IsNullOrWhiteSpace(text) && Patterns.Any(p => p.IsMatch(text));

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        foreach (var p in Patterns)
            text = p.Replace(text, m => m.Groups["keep"].Value + Mask);
        return text;
    }

    /// <summary>Hides sign-in codes in a message that talks about a code, PIN or password.</summary>
    public static string MaskOneTimeCodes(string? text, string? context = null)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return OtpContext.IsMatch(context ?? text) ? OtpDigits.Replace(text, "••••••") : text;
    }
}
