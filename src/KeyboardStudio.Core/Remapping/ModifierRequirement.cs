using KeyboardStudio.Core.Keys;

namespace KeyboardStudio.Core.Remapping;

/// <summary>
/// Exact modifier requirement of a shortcut trigger. For each family (Ctrl, Shift, Alt, Win) the
/// requirement is one of: not pressed, either side, left only, right only. Packed into one byte.
/// </summary>
public readonly struct ModifierRequirement : IEquatable<ModifierRequirement>
{
    private const byte None = 0, Either = 1, LeftOnly = 2, RightOnly = 3;
    private readonly byte _packed;

    private ModifierRequirement(byte packed) => _packed = packed;

    public static ModifierRequirement From(IEnumerable<ushort> modifiers)
    {
        var values = new byte[4];
        foreach (var m in modifiers)
        {
            var family = Modifiers.Family(m);
            if (family == ModifierFamily.None) continue;
            var i = (int)family - 1;
            byte wanted = m switch
            {
                KeyCodes.LeftCtrl or KeyCodes.LeftShift or KeyCodes.LeftAlt or KeyCodes.LeftWin => LeftOnly,
                KeyCodes.RightCtrl or KeyCodes.RightShift or KeyCodes.RightAlt or KeyCodes.RightWin => RightOnly,
                _ => Either,
            };
            // Asking for both sides, or generic plus a side, collapses to "either".
            values[i] = values[i] == None || values[i] == wanted ? wanted : Either;
        }

        return new ModifierRequirement((byte)(values[0] | values[1] << 2 | values[2] << 4 | values[3] << 6));
    }

    private byte Get(int familyIndex) => (byte)((_packed >> (familyIndex * 2)) & 3);

    /// <summary>True when the held sided modifiers satisfy this requirement exactly.</summary>
    public bool Matches(ModifierMask held)
    {
        var h = (int)held;
        for (var i = 0; i < 4; i++)
        {
            var bits = (h >> (i * 2)) & 3; // bit0 = left, bit1 = right
            var ok = Get(i) switch
            {
                None => bits == 0,
                Either => bits != 0,
                LeftOnly => bits == 1,
                _ => bits == 2,
            };
            if (!ok) return false;
        }

        return true;
    }

    /// <summary>Number of side-specific requirements; more specific rules win over generic ones.</summary>
    public int Specificity
    {
        get
        {
            var n = 0;
            for (var i = 0; i < 4; i++) if (Get(i) >= LeftOnly) n++;
            return n;
        }
    }

    /// <summary>True when some modifier state satisfies both requirements.</summary>
    public bool Overlaps(ModifierRequirement other)
    {
        for (var i = 0; i < 4; i++)
        {
            var a = Get(i);
            var b = other.Get(i);
            if (a == b) continue;
            if (a == None || b == None) return false;
            if (a == Either || b == Either) continue;
            return false; // left-only vs right-only
        }

        return true;
    }

    public bool Equals(ModifierRequirement other) => _packed == other._packed;
    public override bool Equals(object? obj) => obj is ModifierRequirement r && Equals(r);
    public override int GetHashCode() => _packed;
}
