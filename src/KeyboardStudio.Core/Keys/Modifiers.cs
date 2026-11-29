namespace KeyboardStudio.Core.Keys;

public enum ModifierFamily : byte
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 3,
    Win = 4,
}

/// <summary>
/// Bit set of sided modifiers. Each family occupies two adjacent bits (left, right) so a
/// family's state is <c>(mask &gt;&gt; (2 * familyIndex)) &amp; 3</c>.
/// </summary>
[Flags]
public enum ModifierMask : byte
{
    None = 0,
    LeftCtrl = 1 << 0,
    RightCtrl = 1 << 1,
    LeftShift = 1 << 2,
    RightShift = 1 << 3,
    LeftAlt = 1 << 4,
    RightAlt = 1 << 5,
    LeftWin = 1 << 6,
    RightWin = 1 << 7,

    AnyCtrl = LeftCtrl | RightCtrl,
    AnyShift = LeftShift | RightShift,
    AnyAlt = LeftAlt | RightAlt,
    AnyWin = LeftWin | RightWin,
    MenuSensitive = AnyAlt | AnyWin,
}

public static class Modifiers
{
    /// <summary>The eight sided modifier keys in mask-bit order.</summary>
    public static readonly ushort[] SidedKeys =
    [
        KeyCodes.LeftCtrl, KeyCodes.RightCtrl,
        KeyCodes.LeftShift, KeyCodes.RightShift,
        KeyCodes.LeftAlt, KeyCodes.RightAlt,
        KeyCodes.LeftWin, KeyCodes.RightWin,
    ];

    public static bool IsModifier(ushort key) => Family(key) != ModifierFamily.None;

    /// <summary>True for physical (sided) modifier keys.</summary>
    public static bool IsSidedModifier(ushort key) => Bit(key) != ModifierMask.None;

    /// <summary>True for the side-agnostic chord modifiers Ctrl, Shift, Alt and Win.</summary>
    public static bool IsGenericModifier(ushort key) =>
        key is KeyCodes.Ctrl or KeyCodes.Shift or KeyCodes.Alt or KeyCodes.Win;

    public static ModifierFamily Family(ushort key) => key switch
    {
        KeyCodes.Ctrl or KeyCodes.LeftCtrl or KeyCodes.RightCtrl => ModifierFamily.Ctrl,
        KeyCodes.Shift or KeyCodes.LeftShift or KeyCodes.RightShift => ModifierFamily.Shift,
        KeyCodes.Alt or KeyCodes.LeftAlt or KeyCodes.RightAlt => ModifierFamily.Alt,
        KeyCodes.Win or KeyCodes.LeftWin or KeyCodes.RightWin => ModifierFamily.Win,
        _ => ModifierFamily.None,
    };

    public static ModifierMask Bit(ushort key) => key switch
    {
        KeyCodes.LeftCtrl => ModifierMask.LeftCtrl,
        KeyCodes.RightCtrl => ModifierMask.RightCtrl,
        KeyCodes.LeftShift => ModifierMask.LeftShift,
        KeyCodes.RightShift => ModifierMask.RightShift,
        KeyCodes.LeftAlt => ModifierMask.LeftAlt,
        KeyCodes.RightAlt => ModifierMask.RightAlt,
        KeyCodes.LeftWin => ModifierMask.LeftWin,
        KeyCodes.RightWin => ModifierMask.RightWin,
        _ => ModifierMask.None,
    };

    public static ModifierMask FamilyMask(ModifierFamily family) => family switch
    {
        ModifierFamily.Ctrl => ModifierMask.AnyCtrl,
        ModifierFamily.Shift => ModifierMask.AnyShift,
        ModifierFamily.Alt => ModifierMask.AnyAlt,
        ModifierFamily.Win => ModifierMask.AnyWin,
        _ => ModifierMask.None,
    };

    /// <summary>Generic chord key for a family (Ctrl, Shift, Alt, Win).</summary>
    public static ushort GenericKey(ModifierFamily family) => family switch
    {
        ModifierFamily.Ctrl => KeyCodes.Ctrl,
        ModifierFamily.Shift => KeyCodes.Shift,
        ModifierFamily.Alt => KeyCodes.Alt,
        ModifierFamily.Win => KeyCodes.Win,
        _ => KeyCodes.None,
    };

    /// <summary>The left-hand key of a family, used when a generic modifier has to be pressed.</summary>
    public static ushort LeftKey(ModifierFamily family) => family switch
    {
        ModifierFamily.Ctrl => KeyCodes.LeftCtrl,
        ModifierFamily.Shift => KeyCodes.LeftShift,
        ModifierFamily.Alt => KeyCodes.LeftAlt,
        ModifierFamily.Win => KeyCodes.LeftWin,
        _ => KeyCodes.None,
    };

    /// <summary>Maps a generic modifier to its left-hand key; sided keys are returned unchanged.</summary>
    public static ushort ToPressable(ushort key) => IsGenericModifier(key) ? LeftKey(Family(key)) : key;

    /// <summary>Order used to display modifiers: Ctrl, Shift, Alt, Win.</summary>
    public static int DisplayOrder(ushort key) => (int)Family(key) * 4 + (key switch
    {
        KeyCodes.Ctrl or KeyCodes.Shift or KeyCodes.Alt or KeyCodes.Win => 0,
        KeyCodes.LeftCtrl or KeyCodes.LeftShift or KeyCodes.LeftAlt or KeyCodes.LeftWin => 1,
        _ => 2,
    });
}
