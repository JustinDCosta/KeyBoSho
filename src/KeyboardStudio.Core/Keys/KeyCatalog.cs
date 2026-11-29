using System.Collections.Frozen;
using System.Globalization;

namespace KeyboardStudio.Core.Keys;

public enum KeyCategory
{
    Letter,
    Digit,
    Function,
    Modifier,
    Navigation,
    Editing,
    Symbol,
    Numpad,
    Media,
    Browser,
    System,
    GenericModifier,
}

/// <param name="Code">Key code (see <see cref="KeyCodes"/>).</param>
/// <param name="Id">Stable identifier used in settings files, e.g. "LeftCtrl".</param>
/// <param name="DisplayName">Human readable name, e.g. "Left Ctrl".</param>
/// <param name="Label">Short keycap legend, e.g. "Ctrl".</param>
public sealed record KeyInfo(ushort Code, string Id, string DisplayName, string Label, KeyCategory Category)
{
    public bool IsModifier => Modifiers.IsModifier(Code);
    public bool IsGenericModifier => Modifiers.IsGenericModifier(Code);
    public override string ToString() => DisplayName;
}

public static class KeyCatalog
{
    private static readonly KeyInfo[] s_all = Build();
    private static readonly FrozenDictionary<ushort, KeyInfo> s_byCode = s_all.ToFrozenDictionary(k => k.Code);
    private static readonly FrozenDictionary<string, KeyInfo> s_byId = BuildIdIndex();

    /// <summary>Every known key, physical keys first, then generic modifiers.</summary>
    public static IReadOnlyList<KeyInfo> All => s_all;

    /// <summary>Keys that exist physically and can be remapped or used as triggers.</summary>
    public static IEnumerable<KeyInfo> PhysicalKeys => s_all.Where(k => k.Category != KeyCategory.GenericModifier);

    public static KeyInfo Get(ushort code) =>
        s_byCode.TryGetValue(code, out var info)
            ? info
            : new KeyInfo(code, FormatUnknownId(code), $"Key 0x{code:X2}", $"0x{code:X2}", KeyCategory.System);

    public static bool IsKnown(ushort code) => s_byCode.ContainsKey(code);

    public static string NameOf(ushort code) => Get(code).DisplayName;

    public static string IdOf(ushort code) => Get(code).Id;

    public static bool TryParse(string? text, out ushort code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (s_byId.TryGetValue(t, out var info))
        {
            code = info.Code;
            return true;
        }

        if (t.StartsWith("VK_0x", StringComparison.OrdinalIgnoreCase) &&
            ushort.TryParse(t.AsSpan(5), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) &&
            hex is > 0 and < KeyCodes.Space)
        {
            code = hex;
            return true;
        }

        return false;
    }

    private static string FormatUnknownId(ushort code) => $"VK_0x{code:X2}";

    private static FrozenDictionary<string, KeyInfo> BuildIdIndex()
    {
        var d = new Dictionary<string, KeyInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in s_all) d[k.Id] = k;

        // Friendly aliases accepted when parsing hand-written files.
        void Alias(string alias, ushort code) => d.TryAdd(alias, s_byCode[code]);
        Alias("Control", KeyCodes.Ctrl);
        Alias("Esc", KeyCodes.Escape);
        Alias("Return", KeyCodes.Enter);
        Alias("Del", KeyCodes.Delete);
        Alias("Ins", KeyCodes.Insert);
        Alias("PgUp", KeyCodes.PageUp);
        Alias("PgDn", KeyCodes.PageDown);
        Alias("Windows", KeyCodes.Win);
        Alias("LCtrl", KeyCodes.LeftCtrl);
        Alias("RCtrl", KeyCodes.RightCtrl);
        Alias("LShift", KeyCodes.LeftShift);
        Alias("RShift", KeyCodes.RightShift);
        Alias("LAlt", KeyCodes.LeftAlt);
        Alias("RAlt", KeyCodes.RightAlt);
        Alias("AltGr", KeyCodes.RightAlt);
        Alias("LWin", KeyCodes.LeftWin);
        Alias("RWin", KeyCodes.RightWin);
        return d.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static KeyInfo[] Build()
    {
        var list = new List<KeyInfo>(220);
        void K(ushort code, string id, string name, string label, KeyCategory cat) =>
            list.Add(new KeyInfo(code, id, name, label, cat));

        for (ushort c = KeyCodes.A; c <= KeyCodes.Z; c++)
        {
            var s = ((char)c).ToString();
            K(c, s, s, s, KeyCategory.Letter);
        }

        for (ushort c = KeyCodes.D0; c <= KeyCodes.D9; c++)
        {
            var s = ((char)c).ToString();
            K(c, s, s, s, KeyCategory.Digit);
        }

        for (var i = 0; i < 24; i++)
        {
            var s = $"F{i + 1}";
            K((ushort)(KeyCodes.F1 + i), s, s, s, KeyCategory.Function);
        }

        K(KeyCodes.LeftCtrl, "LeftCtrl", "Left Ctrl", "Ctrl", KeyCategory.Modifier);
        K(KeyCodes.RightCtrl, "RightCtrl", "Right Ctrl", "Ctrl", KeyCategory.Modifier);
        K(KeyCodes.LeftShift, "LeftShift", "Left Shift", "Shift", KeyCategory.Modifier);
        K(KeyCodes.RightShift, "RightShift", "Right Shift", "Shift", KeyCategory.Modifier);
        K(KeyCodes.LeftAlt, "LeftAlt", "Left Alt", "Alt", KeyCategory.Modifier);
        K(KeyCodes.RightAlt, "RightAlt", "Right Alt", "Alt", KeyCategory.Modifier);
        K(KeyCodes.LeftWin, "LeftWin", "Left Windows", "Win", KeyCategory.Modifier);
        K(KeyCodes.RightWin, "RightWin", "Right Windows", "Win", KeyCategory.Modifier);

        K(KeyCodes.Escape, "Escape", "Esc", "Esc", KeyCategory.Editing);
        K(KeyCodes.Tab, "Tab", "Tab", "Tab", KeyCategory.Editing);
        K(KeyCodes.CapsLock, "CapsLock", "Caps Lock", "Caps Lock", KeyCategory.Editing);
        K(KeyCodes.SpaceBar, "Space", "Space", "Space", KeyCategory.Editing);
        K(KeyCodes.Enter, "Enter", "Enter", "Enter", KeyCategory.Editing);
        K(KeyCodes.Backspace, "Backspace", "Backspace", "Backspace", KeyCategory.Editing);
        K(KeyCodes.Insert, "Insert", "Insert", "Ins", KeyCategory.Editing);
        K(KeyCodes.Delete, "Delete", "Delete", "Del", KeyCategory.Editing);
        K(KeyCodes.Apps, "Menu", "Menu", "Menu", KeyCategory.Editing);

        K(KeyCodes.Home, "Home", "Home", "Home", KeyCategory.Navigation);
        K(KeyCodes.End, "End", "End", "End", KeyCategory.Navigation);
        K(KeyCodes.PageUp, "PageUp", "Page Up", "PgUp", KeyCategory.Navigation);
        K(KeyCodes.PageDown, "PageDown", "Page Down", "PgDn", KeyCategory.Navigation);
        K(KeyCodes.Left, "Left", "Left Arrow", "←", KeyCategory.Navigation);
        K(KeyCodes.Up, "Up", "Up Arrow", "↑", KeyCategory.Navigation);
        K(KeyCodes.Right, "Right", "Right Arrow", "→", KeyCategory.Navigation);
        K(KeyCodes.Down, "Down", "Down Arrow", "↓", KeyCategory.Navigation);

        K(KeyCodes.Oem3, "Backtick", "Backtick (`)", "`", KeyCategory.Symbol);
        K(KeyCodes.OemMinus, "Minus", "Minus (-)", "-", KeyCategory.Symbol);
        K(KeyCodes.OemPlus, "Equals", "Equals (=)", "=", KeyCategory.Symbol);
        K(KeyCodes.Oem4, "LeftBracket", "Left Bracket ([)", "[", KeyCategory.Symbol);
        K(KeyCodes.Oem6, "RightBracket", "Right Bracket (])", "]", KeyCategory.Symbol);
        K(KeyCodes.Oem5, "Backslash", "Backslash (\\)", "\\", KeyCategory.Symbol);
        K(KeyCodes.Oem1, "Semicolon", "Semicolon (;)", ";", KeyCategory.Symbol);
        K(KeyCodes.Oem7, "Quote", "Quote (')", "'", KeyCategory.Symbol);
        K(KeyCodes.OemComma, "Comma", "Comma (,)", ",", KeyCategory.Symbol);
        K(KeyCodes.OemPeriod, "Period", "Period (.)", ".", KeyCategory.Symbol);
        K(KeyCodes.Oem2, "Slash", "Slash (/)", "/", KeyCategory.Symbol);
        K(KeyCodes.Oem102, "IntlBackslash", "International Backslash", "\\", KeyCategory.Symbol);
        K(KeyCodes.Oem8, "Oem8", "OEM 8", "OEM8", KeyCategory.Symbol);

        for (var i = 0; i < 10; i++)
            K((ushort)(KeyCodes.Numpad0 + i), $"Numpad{i}", $"Numpad {i}", i.ToString(CultureInfo.InvariantCulture), KeyCategory.Numpad);
        K(KeyCodes.NumLock, "NumLock", "Num Lock", "Num", KeyCategory.Numpad);
        K(KeyCodes.Divide, "NumpadDivide", "Numpad /", "/", KeyCategory.Numpad);
        K(KeyCodes.Multiply, "NumpadMultiply", "Numpad *", "*", KeyCategory.Numpad);
        K(KeyCodes.Subtract, "NumpadSubtract", "Numpad -", "-", KeyCategory.Numpad);
        K(KeyCodes.Add, "NumpadAdd", "Numpad +", "+", KeyCategory.Numpad);
        K(KeyCodes.Decimal, "NumpadDecimal", "Numpad .", ".", KeyCategory.Numpad);
        K(KeyCodes.NumpadEnter, "NumpadEnter", "Numpad Enter", "Enter", KeyCategory.Numpad);
        K(KeyCodes.Separator, "NumpadSeparator", "Numpad Separator", "Sep", KeyCategory.Numpad);
        K(KeyCodes.Clear, "Clear", "Clear (Numpad 5)", "Clear", KeyCategory.Numpad);

        K(KeyCodes.PrintScreen, "PrintScreen", "Print Screen", "PrtSc", KeyCategory.System);
        K(KeyCodes.ScrollLock, "ScrollLock", "Scroll Lock", "ScrLk", KeyCategory.System);
        K(KeyCodes.Pause, "Pause", "Pause", "Pause", KeyCategory.System);
        K(KeyCodes.Cancel, "Break", "Break", "Break", KeyCategory.System);
        K(KeyCodes.Sleep, "Sleep", "Sleep", "Sleep", KeyCategory.System);
        K(KeyCodes.Kana, "Kana", "Kana / Hangul", "Kana", KeyCategory.System);
        K(KeyCodes.Kanji, "Kanji", "Kanji / Hanja", "Kanji", KeyCategory.System);
        K(KeyCodes.Convert, "Convert", "IME Convert", "Conv", KeyCategory.System);
        K(KeyCodes.NonConvert, "NonConvert", "IME Non-convert", "NConv", KeyCategory.System);

        K(KeyCodes.VolumeMute, "VolumeMute", "Volume Mute", "Mute", KeyCategory.Media);
        K(KeyCodes.VolumeDown, "VolumeDown", "Volume Down", "Vol-", KeyCategory.Media);
        K(KeyCodes.VolumeUp, "VolumeUp", "Volume Up", "Vol+", KeyCategory.Media);
        K(KeyCodes.MediaPlayPause, "MediaPlayPause", "Play / Pause", "Play", KeyCategory.Media);
        K(KeyCodes.MediaStop, "MediaStop", "Stop Media", "Stop", KeyCategory.Media);
        K(KeyCodes.MediaPrevious, "MediaPrevious", "Previous Track", "Prev", KeyCategory.Media);
        K(KeyCodes.MediaNext, "MediaNext", "Next Track", "Next", KeyCategory.Media);
        K(KeyCodes.LaunchMediaSelect, "LaunchMediaSelect", "Media Player", "Media", KeyCategory.Media);

        K(KeyCodes.BrowserBack, "BrowserBack", "Browser Back", "Back", KeyCategory.Browser);
        K(KeyCodes.BrowserForward, "BrowserForward", "Browser Forward", "Fwd", KeyCategory.Browser);
        K(KeyCodes.BrowserRefresh, "BrowserRefresh", "Browser Refresh", "Refresh", KeyCategory.Browser);
        K(KeyCodes.BrowserStop, "BrowserStop", "Browser Stop", "Stop", KeyCategory.Browser);
        K(KeyCodes.BrowserSearch, "BrowserSearch", "Browser Search", "Search", KeyCategory.Browser);
        K(KeyCodes.BrowserFavorites, "BrowserFavorites", "Browser Favorites", "Fav", KeyCategory.Browser);
        K(KeyCodes.BrowserHome, "BrowserHome", "Browser Home", "Home", KeyCategory.Browser);
        K(KeyCodes.LaunchMail, "LaunchMail", "Mail", "Mail", KeyCategory.Browser);
        K(KeyCodes.LaunchApp1, "LaunchApp1", "Launch App 1", "App1", KeyCategory.Browser);
        K(KeyCodes.LaunchApp2, "LaunchApp2", "Launch App 2 (Calculator)", "Calc", KeyCategory.Browser);

        K(KeyCodes.Ctrl, "Ctrl", "Ctrl", "Ctrl", KeyCategory.GenericModifier);
        K(KeyCodes.Shift, "Shift", "Shift", "Shift", KeyCategory.GenericModifier);
        K(KeyCodes.Alt, "Alt", "Alt", "Alt", KeyCategory.GenericModifier);
        K(KeyCodes.Win, "Win", "Win", "Win", KeyCategory.GenericModifier);

        return list.ToArray();
    }

    public static string CategoryName(KeyCategory category) => category switch
    {
        KeyCategory.Letter => "Letters",
        KeyCategory.Digit => "Numbers",
        KeyCategory.Function => "Function keys",
        KeyCategory.Modifier => "Modifiers",
        KeyCategory.Navigation => "Navigation keys",
        KeyCategory.Editing => "Editing keys",
        KeyCategory.Symbol => "Symbols",
        KeyCategory.Numpad => "Numpad",
        KeyCategory.Media => "Media keys",
        KeyCategory.Browser => "Browser & apps",
        KeyCategory.System => "System keys",
        KeyCategory.GenericModifier => "Modifiers (either side)",
        _ => category.ToString(),
    };
}
