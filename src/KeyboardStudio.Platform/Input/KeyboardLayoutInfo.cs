using KeyboardStudio.Core.Keys;
using static KeyboardStudio.Platform.Native.NativeMethods;

namespace KeyboardStudio.Platform.Input;

/// <summary>Keyboard-layout aware helpers for drawing keycaps.</summary>
public static class KeyboardLayoutInfo
{
    /// <summary>Virtual key produced by a physical key position (scan code) in the current layout.</summary>
    public static ushort VirtualKeyForScanCode(ushort scanCode, bool extended)
    {
        var hkl = GetKeyboardLayout(0);
        var code = extended ? 0xE000u | scanCode : scanCode;
        return (ushort)MapVirtualKeyExW(code, MAPVK_VSC_TO_VK_EX, hkl);
    }

    /// <summary>
    /// Keycap legend in the user's current layout for character keys (letters, digits, symbols);
    /// the catalog label for everything else.
    /// </summary>
    public static string Label(ushort key)
    {
        var info = KeyCatalog.Get(key);
        if (info.Category is KeyCategory.Letter or KeyCategory.Digit or KeyCategory.Symbol)
        {
            var hkl = GetKeyboardLayout(0);
            var ch = MapVirtualKeyExW(key, MAPVK_VK_TO_CHAR, hkl) & 0x7FFF_FFFF; // high bit marks dead keys
            if (ch is > 0x20 and < 0xFFFF) return char.ToUpperInvariant((char)ch).ToString();
        }

        return info.Label;
    }
}
