using System.Text;

namespace KeyboardStudio.Core.Keys;

/// <summary>
/// An immutable key combination: zero or more modifiers plus one main key, e.g. Ctrl + Shift + K.
/// Modifiers may be side-agnostic (Ctrl) or sided (LeftCtrl). A chord whose main key is itself a
/// modifier and has no other modifiers represents that single key (e.g. "LeftCtrl").
/// </summary>
public sealed class KeyChord : IEquatable<KeyChord>
{
    private readonly ushort[] _modifiers;

    public KeyChord(ushort key, params IEnumerable<ushort> modifiers)
    {
        Key = key;
        _modifiers = modifiers
            .Where(m => m != KeyCodes.None && m != key)
            .Distinct()
            .OrderBy(Keys.Modifiers.DisplayOrder)
            .ToArray();
    }

    public static KeyChord Single(ushort key) => new(key);

    /// <summary>The main key.</summary>
    public ushort Key { get; }

    /// <summary>Modifier keys in display order (Ctrl, Shift, Alt, Win).</summary>
    public IReadOnlyList<ushort> Modifiers => _modifiers;

    public bool HasModifiers => _modifiers.Length > 0;

    /// <summary>All keys in press order: modifiers first, then the main key.</summary>
    public IEnumerable<ushort> AllKeys => _modifiers.Append(Key);

    /// <summary>True when every modifier is a real modifier and the main key is not a generic modifier.</summary>
    public bool IsWellFormed =>
        Key != KeyCodes.None &&
        !Keys.Modifiers.IsGenericModifier(Key) &&
        _modifiers.All(Keys.Modifiers.IsModifier);

    public override string ToString() => Format(" + ");

    public string Format(string separator)
    {
        var sb = new StringBuilder();
        foreach (var m in _modifiers)
        {
            sb.Append(KeyCatalog.NameOf(m)).Append(separator);
        }

        sb.Append(KeyCatalog.NameOf(Key));
        return sb.ToString();
    }

    /// <summary>Serialized form, e.g. "Ctrl+Shift+K".</summary>
    public string ToId()
    {
        var sb = new StringBuilder();
        foreach (var m in _modifiers) sb.Append(KeyCatalog.IdOf(m)).Append('+');
        sb.Append(KeyCatalog.IdOf(Key));
        return sb.ToString();
    }

    public static bool TryParse(string? text, out KeyChord? chord)
    {
        chord = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Split on '+', but allow the main key itself to be "+" written as "Ctrl++" is not supported;
        // ids never contain '+' (NumpadAdd / Equals are used instead).
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        var codes = new List<ushort>(parts.Length);
        foreach (var p in parts)
        {
            if (!KeyCatalog.TryParse(p, out var code)) return false;
            codes.Add(code);
        }

        var main = codes[^1];
        chord = new KeyChord(main, codes.Take(codes.Count - 1));
        return true;
    }

    public static KeyChord Parse(string text) =>
        TryParse(text, out var chord) ? chord! : throw new FormatException($"'{text}' is not a valid key combination.");

    public bool Equals(KeyChord? other) =>
        other is not null && Key == other.Key && _modifiers.AsSpan().SequenceEqual(other._modifiers);

    public override bool Equals(object? obj) => obj is KeyChord c && Equals(c);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Key);
        foreach (var m in _modifiers) h.Add(m);
        return h.ToHashCode();
    }

    public static bool operator ==(KeyChord? a, KeyChord? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(KeyChord? a, KeyChord? b) => !(a == b);
}
