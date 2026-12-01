using System.Globalization;

namespace NeveMedia.Desktop.Services.Capture;

[Flags]
public enum CaptureModifiers : uint { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 }

/// <summary>Canonical, layout-independent RegisterHotKey gesture. Parsing has no OS dependencies.</summary>
public readonly record struct CaptureHotkey(CaptureModifiers Modifiers, uint VirtualKey)
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Tab"] = 9, ["Enter"] = 13, ["Escape"] = 27,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Home"] = 0x24, ["End"] = 0x23,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Left"] = 0x25, ["Up"] = 0x26,
        ["Right"] = 0x27, ["Down"] = 0x28, ["PrintScreen"] = 0x2C, ["Backspace"] = 8
    };

    public static bool TryParse(string? text, out CaptureHotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        CaptureModifiers modifiers = 0;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var modifier = parts[i].ToUpperInvariant() switch
            { "CTRL" => CaptureModifiers.Ctrl, "ALT" => CaptureModifiers.Alt, "SHIFT" => CaptureModifiers.Shift, "WIN" => CaptureModifiers.Win, _ => CaptureModifiers.None };
            if (modifier == 0 || (modifiers & modifier) != 0) return false;
            modifiers |= modifier;
        }
        string key = parts[^1].ToUpperInvariant();
        uint vk;
        if (key.Length == 1 && (key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) vk = key[0];
        else if (key.StartsWith('F') && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int f) && f is >= 1 and <= 24) vk = (uint)(0x6F + f);
        else if (!NamedKeys.TryGetValue(key, out vk)) return false;
        if (modifiers == 0 && vk is not (>= 0x70 and <= 0x87)) return false;
        hotkey = new(modifiers, vk); return true;
    }

    public override string ToString()
    {
        uint virtualKey = VirtualKey;
        List<string> parts = [];
        foreach (var m in new[] { CaptureModifiers.Ctrl, CaptureModifiers.Alt, CaptureModifiers.Shift, CaptureModifiers.Win })
            if (Modifiers.HasFlag(m)) parts.Add(m.ToString());
        parts.Add(VirtualKey switch
        {
            >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)VirtualKey).ToString(),
            >= 0x70 and <= 0x87 => "F" + (VirtualKey - 0x6F).ToString(CultureInfo.InvariantCulture),
            _ => NamedKeys.FirstOrDefault(p => p.Value == virtualKey).Key ?? "Unknown"
        });
        return string.Join('+', parts);
    }

    public static string ConflictMessage(string text) => $"Phím tắt {text} đang bị ứng dụng khác dùng (ví dụ Feishu). Đổi trong Cài đặt > Chụp màn hình.";
}
