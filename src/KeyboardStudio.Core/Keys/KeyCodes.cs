namespace KeyboardStudio.Core.Keys;

/// <summary>
/// Key codes used throughout Keyboard Studio. Values 0x00-0xFF are Windows virtual-key codes.
/// Values above 0xFF are Keyboard Studio pseudo codes for keys Windows does not distinguish by
/// virtual-key code alone (numpad Enter) or for side-agnostic modifiers (Win).
/// </summary>
public static class KeyCodes
{
    /// <summary>Exclusive upper bound of the key code space.</summary>
    public const int Space = 0x200;

    public const ushort None = 0x00;
    public const ushort Cancel = 0x03;
    public const ushort Backspace = 0x08;
    public const ushort Tab = 0x09;
    public const ushort Clear = 0x0C;
    public const ushort Enter = 0x0D;
    public const ushort Shift = 0x10;       // side-agnostic, chords only
    public const ushort Ctrl = 0x11;        // side-agnostic, chords only
    public const ushort Alt = 0x12;         // side-agnostic, chords only
    public const ushort Pause = 0x13;
    public const ushort CapsLock = 0x14;
    public const ushort Kana = 0x15;
    public const ushort Kanji = 0x19;
    public const ushort Escape = 0x1B;
    public const ushort Convert = 0x1C;
    public const ushort NonConvert = 0x1D;
    public const ushort SpaceBar = 0x20;
    public const ushort PageUp = 0x21;
    public const ushort PageDown = 0x22;
    public const ushort End = 0x23;
    public const ushort Home = 0x24;
    public const ushort Left = 0x25;
    public const ushort Up = 0x26;
    public const ushort Right = 0x27;
    public const ushort Down = 0x28;
    public const ushort PrintScreen = 0x2C;
    public const ushort Insert = 0x2D;
    public const ushort Delete = 0x2E;
    public const ushort D0 = 0x30;
    public const ushort D9 = 0x39;
    public const ushort A = 0x41;
    public const ushort Z = 0x5A;
    public const ushort LeftWin = 0x5B;
    public const ushort RightWin = 0x5C;
    public const ushort Apps = 0x5D;
    public const ushort Sleep = 0x5F;
    public const ushort Numpad0 = 0x60;
    public const ushort Numpad9 = 0x69;
    public const ushort Multiply = 0x6A;
    public const ushort Add = 0x6B;
    public const ushort Separator = 0x6C;
    public const ushort Subtract = 0x6D;
    public const ushort Decimal = 0x6E;
    public const ushort Divide = 0x6F;
    public const ushort F1 = 0x70;
    public const ushort F12 = 0x7B;
    public const ushort F13 = 0x7C;
    public const ushort F24 = 0x87;
    public const ushort NumLock = 0x90;
    public const ushort ScrollLock = 0x91;
    public const ushort LeftShift = 0xA0;
    public const ushort RightShift = 0xA1;
    public const ushort LeftCtrl = 0xA2;
    public const ushort RightCtrl = 0xA3;
    public const ushort LeftAlt = 0xA4;
    public const ushort RightAlt = 0xA5;
    public const ushort BrowserBack = 0xA6;
    public const ushort BrowserForward = 0xA7;
    public const ushort BrowserRefresh = 0xA8;
    public const ushort BrowserStop = 0xA9;
    public const ushort BrowserSearch = 0xAA;
    public const ushort BrowserFavorites = 0xAB;
    public const ushort BrowserHome = 0xAC;
    public const ushort VolumeMute = 0xAD;
    public const ushort VolumeDown = 0xAE;
    public const ushort VolumeUp = 0xAF;
    public const ushort MediaNext = 0xB0;
    public const ushort MediaPrevious = 0xB1;
    public const ushort MediaStop = 0xB2;
    public const ushort MediaPlayPause = 0xB3;
    public const ushort LaunchMail = 0xB4;
    public const ushort LaunchMediaSelect = 0xB5;
    public const ushort LaunchApp1 = 0xB6;
    public const ushort LaunchApp2 = 0xB7;
    public const ushort Oem1 = 0xBA;
    public const ushort OemPlus = 0xBB;
    public const ushort OemComma = 0xBC;
    public const ushort OemMinus = 0xBD;
    public const ushort OemPeriod = 0xBE;
    public const ushort Oem2 = 0xBF;
    public const ushort Oem3 = 0xC0;
    public const ushort Oem4 = 0xDB;
    public const ushort Oem5 = 0xDC;
    public const ushort Oem6 = 0xDD;
    public const ushort Oem7 = 0xDE;
    public const ushort Oem8 = 0xDF;
    public const ushort Oem102 = 0xE2;
    public const ushort Packet = 0xE7;

    /// <summary>Unassigned key injected to stop Windows treating a lone Win/Alt release as "open Start/menu bar".</summary>
    public const ushort MaskKey = 0xFF;

    /// <summary>Side-agnostic Windows key (pseudo code, chords only).</summary>
    public const ushort Win = 0x107;

    /// <summary>Numpad Enter (VK_RETURN with the extended flag).</summary>
    public const ushort NumpadEnter = 0x10D;
}
