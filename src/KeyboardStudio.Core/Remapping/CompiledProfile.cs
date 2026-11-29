using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Remapping;

/// <summary>
/// Read-only lookup tables built from a profile (optionally layered over an inherited profile) for
/// use on the hook thread. Invalid or disabled entries are dropped during compilation so a
/// hand-edited settings file can never crash or confuse the engine.
/// </summary>
public sealed class CompiledProfile
{
    private readonly KeyChord?[] _remaps = new KeyChord?[KeyCodes.Space];
    private readonly bool[] _hasRemap = new bool[KeyCodes.Space];
    private readonly Dictionary<ushort, Entry[]> _primary;
    private readonly Dictionary<ushort, Entry[]> _inherited;
    private readonly Entry[] _toggles;

    private readonly record struct Entry(ShortcutRule Rule, ModifierRequirement Requirement, ushort Key);

    public static readonly CompiledProfile Empty = new(null, null);

    private CompiledProfile(Profile? primary, Profile? inherited)
    {
        Id = primary?.Id ?? Guid.Empty;
        Name = primary?.Name ?? "(none)";
        InheritedId = inherited?.Id;

        if (inherited is not null) AddRemaps(inherited);
        if (primary is not null) AddRemaps(primary);

        _primary = BuildShortcuts(primary);
        _inherited = BuildShortcuts(inherited);
        _toggles = _primary.Values.Concat(_inherited.Values)
            .SelectMany(e => e)
            .Where(e => e.Rule.Action.Kind == ActionKind.ToggleRemapping)
            .ToArray();

        RemapCount = _hasRemap.Count(h => h);
        ShortcutCount = _primary.Values.Sum(e => e.Length) + _inherited.Values.Sum(e => e.Length);
    }

    public Guid Id { get; }

    public string Name { get; }

    public Guid? InheritedId { get; }

    public int RemapCount { get; }

    public int ShortcutCount { get; }

    public static CompiledProfile Compile(Profile primary, Profile? inherited = null) => new(primary, inherited);

    /// <summary>Looks up a key remap. <paramref name="target"/> is null when the key is disabled.</summary>
    public bool TryGetRemap(ushort key, out KeyChord? target)
    {
        if (key < KeyCodes.Space && _hasRemap[key])
        {
            target = _remaps[key];
            return true;
        }

        target = null;
        return false;
    }

    public ShortcutRule? MatchShortcut(ushort key, ModifierMask held) =>
        Match(_primary, key, held) ?? Match(_inherited, key, held);

    /// <summary>Matches only "toggle remapping" rules; used while remapping is paused.</summary>
    public ShortcutRule? MatchToggle(ushort key, ModifierMask held)
    {
        foreach (var e in _toggles)
            if (e.Key == key && e.Requirement.Matches(held)) return e.Rule;
        return null;
    }

    private static ShortcutRule? Match(Dictionary<ushort, Entry[]> table, ushort key, ModifierMask held)
    {
        if (!table.TryGetValue(key, out var entries)) return null;
        foreach (var e in entries)
            if (e.Requirement.Matches(held)) return e.Rule;
        return null;
    }

    private void AddRemaps(Profile profile)
    {
        var seen = new HashSet<ushort>();
        foreach (var r in profile.KeyRemaps)
        {
            if (!r.Enabled || !IsValidSource(r.From) || !seen.Add(r.From)) continue;
            KeyChord? target = null;
            if (r.To is not null)
            {
                target = NormalizeOutput(r.To);
                if (target is null) continue; // malformed target
                if (!target.HasModifiers && target.Key == r.From) continue; // no-op
            }

            _remaps[r.From] = target;
            _hasRemap[r.From] = true;
        }
    }

    private static Dictionary<ushort, Entry[]> BuildShortcuts(Profile? profile)
    {
        var result = new Dictionary<ushort, Entry[]>();
        if (profile is null) return result;

        var byKey = new Dictionary<ushort, List<(Entry Entry, int Order)>>();
        var order = 0;
        foreach (var rule in profile.Shortcuts)
        {
            order++;
            if (!rule.Enabled || !IsValidTrigger(rule.Trigger) || !IsValidAction(rule.Action)) continue;
            var req = ModifierRequirement.From(rule.Trigger.Modifiers);
            var key = rule.Trigger.Key;
            if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
            if (list.Any(x => x.Entry.Requirement.Equals(req))) continue; // exact duplicate: first wins
            list.Add((new Entry(rule, req, key), order));
        }

        foreach (var (key, list) in byKey)
            result[key] = list
                .OrderByDescending(x => x.Entry.Requirement.Specificity)
                .ThenBy(x => x.Order)
                .Select(x => x.Entry)
                .ToArray();
        return result;
    }

    public static bool IsValidSource(ushort key) =>
        key is > KeyCodes.None and < KeyCodes.Space &&
        key != KeyCodes.MaskKey && key != KeyCodes.Packet &&
        !Modifiers.IsGenericModifier(key);

    public static bool IsValidTrigger(KeyChord? trigger) =>
        trigger is not null &&
        IsValidSource(trigger.Key) &&
        !Modifiers.IsModifier(trigger.Key) &&
        trigger.Modifiers.All(Modifiers.IsModifier);

    public static bool IsValidAction(RuleAction action) => action.Kind switch
    {
        ActionKind.SendKeys => action.Keys is not null && NormalizeOutput(action.Keys) is not null,
        ActionKind.TypeText => !string.IsNullOrEmpty(action.Text),
        ActionKind.Macro => action.Steps is { Count: > 0 },
        ActionKind.Launch => !string.IsNullOrWhiteSpace(action.Target),
        ActionKind.SwitchProfile => action.ProfileId is not null,
        ActionKind.ToggleRemapping or ActionKind.Disable => true,
        _ => false,
    };

    /// <summary>Validates an output chord and turns a generic main key (e.g. "Ctrl") into its left-hand key.</summary>
    public static KeyChord? NormalizeOutput(KeyChord chord)
    {
        var key = Modifiers.ToPressable(chord.Key);
        if (key is KeyCodes.None or KeyCodes.MaskKey or KeyCodes.Packet || key >= KeyCodes.Space) return null;
        if (!chord.Modifiers.All(Modifiers.IsModifier)) return null;
        return key == chord.Key ? chord : new KeyChord(key, chord.Modifiers);
    }
}
