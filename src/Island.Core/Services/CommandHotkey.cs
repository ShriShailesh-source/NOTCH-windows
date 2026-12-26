using Island.Core.Interop;

namespace Island.Core.Services;

/// <summary>The keyboard shortcut that opens the Command Centre from anywhere.</summary>
public static class CommandHotkey
{
    public const string Default = "Ctrl+Alt+Space";
    public const string Off = "Off";

    /// <summary>The choices offered in Settings.</summary>
    public static readonly IReadOnlyList<string> Choices = new[]
    {
        Default, "Ctrl+Shift+Space", "Ctrl+Alt+I", "Ctrl+Shift+F10", Off
    };

    public static bool IsOff(string? combo) => string.Equals(combo?.Trim(), Off, StringComparison.OrdinalIgnoreCase);

    /// <summary>A shortcut that another app holds is reported once, not at every start.</summary>
    public static bool ShouldWarn(string combo, string? alreadyWarnedFor)
        => !string.Equals(combo, alreadyWarnedFor, StringComparison.OrdinalIgnoreCase);

    public static bool TryParse(string? combo, out uint modifiers, out uint vk)
    {
        modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        vk = NativeMethods.VK_SPACE;
        if (string.IsNullOrWhiteSpace(combo))
            return true;

        uint parsedMods = 0;
        uint parsedVk = 0;
        foreach (var rawPart in combo.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = rawPart.Trim().ToUpperInvariant();
            switch (token)
            {
                case "CTRL":
                case "CONTROL":
                    parsedMods |= NativeMethods.MOD_CONTROL;
                    break;
                case "ALT":
                    parsedMods |= NativeMethods.MOD_ALT;
                    break;
                case "SHIFT":
                    parsedMods |= NativeMethods.MOD_SHIFT;
                    break;
                case "SPACE":
                    parsedVk = NativeMethods.VK_SPACE;
                    break;
                default:
                    if (token.Length == 1 && token[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                        parsedVk = token[0];
                    else if (token.Length is 2 or 3 && token[0] == 'F' &&
                             int.TryParse(token.AsSpan(1), out int fn) && fn is >= 1 and <= 12)
                        parsedVk = (uint)(0x70 + fn - 1); // VK_F1..VK_F12
                    else
                        return false;
                    break;
            }
        }

        if (parsedMods != 0 && parsedVk != 0)
        {
            modifiers = parsedMods;
            vk = parsedVk;
            return true;
        }

        return false;
    }
}
