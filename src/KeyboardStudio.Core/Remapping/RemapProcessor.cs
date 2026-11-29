using System.Numerics;
using System.Runtime.InteropServices;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Remapping;

public readonly record struct KeyStroke(ushort Key, bool Down)
{
    public override string ToString() => $"{KeyCatalog.IdOf(Key)}{(Down ? "↓" : "↑")}";
}

/// <summary>Side effects requested by <see cref="RemapProcessor"/>.</summary>
public interface IRemapOutput
{
    /// <summary>Injects key strokes immediately, tagged as engine input so the hook ignores them.</summary>
    void Send(ReadOnlySpan<KeyStroke> strokes);

    /// <summary>
    /// Runs an action asynchronously (macro, text, launch, profile switch, toggle). When
    /// <paramref name="token"/> is non-zero the host must call <see cref="RemapProcessor.CompleteAction"/>
    /// on the processor thread once the action has finished sending input.
    /// </summary>
    void Dispatch(ShortcutRule rule, int token);
}

public enum ResetMode
{
    /// <summary>Release injected keys; swallow the key-ups of keys whose press was handled.</summary>
    Pause,

    /// <summary>Release injected keys and forget all key state (desktop switch, session lock).</summary>
    Forget,
}

/// <summary>
/// The remapping state machine. Pure logic, no Win32: it receives physical key events and decides
/// whether to swallow each one and what to inject instead. It must be called from a single thread
/// (the hook thread).
///
/// Pipeline per key press:
/// 1. Emergency stop: physical Left Shift + Right Shift + Esc pauses everything.
/// 2. Key remaps translate the physical key into a logical key (or a combination, or nothing).
/// 3. Shortcut rules match the logical key against the logical modifier state (exact match).
///
/// The decision taken on key-down is recorded per physical key and replayed on key-up, so a profile
/// change while a key is held can never leave a key stuck down.
/// </summary>
public sealed class RemapProcessor
{
    private enum Kind : byte
    {
        None,
        Pass,
        Remap,
        Disabled,
        ChordOut,
        Shortcut,
        Swallowed,
    }

    private struct Active
    {
        public Kind Kind;
        public ushort Logical;
        public ushort Out;
        public ModifierMask Pressed;
        public ModifierMask Released;
    }

    private readonly IRemapOutput _output;
    private readonly bool[] _phys = new bool[KeyCodes.Space];
    private readonly bool[] _os = new bool[KeyCodes.Space];
    private readonly bool[] _injected = new bool[KeyCodes.Space];
    private readonly Active[] _active = new Active[KeyCodes.Space];
    private readonly byte[] _logicalCount = new byte[8];
    private readonly List<KeyStroke> _buffer = new(16);
    private readonly Dictionary<int, ModifierMask> _pendingRestore = [];
    private ModifierMask _releasedByUs;
    private int _nextToken;

    public RemapProcessor(IRemapOutput output) => _output = output;

    /// <summary>Profile currently applied. Can be swapped at any time from the processor thread.</summary>
    public CompiledProfile Profile { get; set; } = CompiledProfile.Empty;

    public bool Paused { get; private set; }

    /// <summary>Raised (on the processor thread) when the emergency shortcut paused remapping.</summary>
    public event Action? EmergencyStop;

    /// <summary>Sided modifiers the user is holding after key remaps are applied.</summary>
    public ModifierMask LogicalModifiers
    {
        get
        {
            var m = 0;
            for (var i = 0; i < 8; i++) if (_logicalCount[i] > 0) m |= 1 << i;
            return (ModifierMask)m;
        }
    }

    /// <summary>Sided modifiers Windows currently believes are down (as far as this processor knows).</summary>
    public ModifierMask OsModifiers
    {
        get
        {
            var m = 0;
            for (var i = 0; i < 8; i++) if (_os[Modifiers.SidedKeys[i]]) m |= 1 << i;
            return (ModifierMask)m;
        }
    }

    public bool IsPhysicallyDown(ushort key) => key < KeyCodes.Space && _phys[key];

    /// <summary>Processes one physical (or foreign injected) key event. Returns true to swallow it.</summary>
    public bool Process(ushort key, bool down)
    {
        if (key is KeyCodes.None or KeyCodes.MaskKey or KeyCodes.Packet || key >= KeyCodes.Space) return false;

        ref var a = ref _active[key];
        if (down)
        {
            var wasDown = _phys[key];
            _phys[key] = true;
            var isRepeat = wasDown && a.Kind != Kind.None;

            // Emergency stop: Left Shift + Right Shift + Esc held together, pressed in any order.
            if (!Paused && key is KeyCodes.Escape or KeyCodes.LeftShift or KeyCodes.RightShift &&
                _phys[KeyCodes.Escape] && _phys[KeyCodes.LeftShift] && _phys[KeyCodes.RightShift])
            {
                Reset(ResetMode.Pause);
                Paused = true;
                // A fresh press was never seen by Windows, so its release must be swallowed too.
                if (!isRepeat) a = new Active { Kind = Kind.Swallowed };
                EmergencyStop?.Invoke();
                return true;
            }

            if (isRepeat) return Repeat(ref a);
            return Paused ? PausedDown(key, ref a) : Down(key, ref a);
        }

        _phys[key] = false;
        if (a.Kind == Kind.None)
        {
            // Press happened before we started (or before a Forget reset): let the release through.
            _os[key] = false;
            _injected[key] = false;
            return false;
        }

        var swallow = Up(ref a);
        a = default;
        return swallow;
    }

    /// <summary>Records input injected by the host's macro worker so the OS key state stays accurate.</summary>
    public void ObserveInjected(ushort key, bool down)
    {
        if (key is KeyCodes.None or KeyCodes.MaskKey or KeyCodes.Packet || key >= KeyCodes.Space) return;
        _os[key] = down;
    }

    /// <summary>Called when an asynchronous action finished; restores modifiers the user still holds.</summary>
    public void CompleteAction(int token)
    {
        if (!_pendingRestore.Remove(token, out var released)) return;
        _buffer.Clear();
        var restored = Restore(released);
        if ((restored & ModifierMask.MenuSensitive) != 0) AddMask();
        Flush();
    }

    public void SetPaused(bool paused)
    {
        if (paused == Paused) return;
        if (paused) Reset(ResetMode.Pause);
        Paused = paused;
    }

    /// <summary>Releases everything this processor injected and clears transient state.</summary>
    public void Reset(ResetMode mode)
    {
        _buffer.Clear();
        var menu = false;
        for (var k = 1; k < KeyCodes.Space; k++)
            if (_injected[k] && _os[k] && (Modifiers.Bit((ushort)k) & ModifierMask.MenuSensitive) != 0)
                menu = true;
        if (menu) AddMask();
        for (var k = 1; k < KeyCodes.Space; k++)
            if (_injected[k] && _os[k]) Add((ushort)k, false);
        Flush();

        _releasedByUs = ModifierMask.None;
        _pendingRestore.Clear();
        Array.Clear(_logicalCount);

        for (var k = 1; k < KeyCodes.Space; k++)
        {
            ref var a = ref _active[k];
            if (mode == ResetMode.Forget)
            {
                a = default;
                _phys[k] = false;
                _os[k] = false;
                _injected[k] = false;
                continue;
            }

            if (a.Kind == Kind.None) continue;
            if (a.Kind == Kind.Pass)
            {
                if (Modifiers.IsSidedModifier(a.Logical)) AddLogical(a.Logical);
            }
            else
            {
                a = new Active { Kind = Kind.Swallowed };
            }
        }
    }

    private bool PausedDown(ushort key, ref Active a)
    {
        if (!Modifiers.IsModifier(key) && Profile.MatchToggle(key, OsModifiers) is { } rule)
        {
            a = new Active { Kind = Kind.Swallowed };
            _buffer.Clear();
            MaskIfMenuSensitive();
            Flush();
            _output.Dispatch(rule, 0);
            return true;
        }

        PassDown(key, ref a);
        return false;
    }

    private bool Down(ushort key, ref Active a)
    {
        if (Profile.TryGetRemap(key, out var target))
        {
            if (target is null)
            {
                a = new Active { Kind = Kind.Disabled };
                _buffer.Clear();
                MaskIfMenuSensitive();
                Flush();
                return true;
            }

            if (!target.HasModifiers)
            {
                var t = target.Key;
                if (Modifiers.IsSidedModifier(t))
                {
                    a = new Active { Kind = Kind.Remap, Logical = t, Out = t };
                    AddLogical(t);
                    _buffer.Clear();
                    Add(t, true);
                    Flush();
                    return true;
                }

                return LogicalKeyDown(ref a, t, remapped: true);
            }

            // A single key producing a combination.
            _buffer.Clear();
            var pressed = ModifierMask.None;
            foreach (var m in target.Modifiers)
            {
                if (Satisfied(m, OsModifiers)) continue;
                var pk = Modifiers.ToPressable(m);
                Add(pk, true);
                pressed |= Modifiers.Bit(pk);
            }

            Add(target.Key, true);
            Flush();
            a = new Active { Kind = Kind.ChordOut, Out = target.Key, Pressed = pressed };
            return true;
        }

        if (Modifiers.IsModifier(key))
        {
            PassDown(key, ref a);
            return false;
        }

        return LogicalKeyDown(ref a, key, remapped: false);
    }

    private bool LogicalKeyDown(ref Active a, ushort logical, bool remapped)
    {
        if (Profile.MatchShortcut(logical, LogicalModifiers) is { } rule)
            return Activate(ref a, rule);

        if (remapped)
        {
            a = new Active { Kind = Kind.Remap, Logical = logical, Out = logical };
            _buffer.Clear();
            Add(logical, true);
            Flush();
            return true;
        }

        PassDown(logical, ref a);
        return false;
    }

    private bool Activate(ref Active a, ShortcutRule rule)
    {
        var action = rule.Action;
        switch (action.Kind)
        {
            case ActionKind.SendKeys when action.Keys is not null && CompiledProfile.NormalizeOutput(action.Keys) is { } chord:
            {
                _buffer.Clear();
                var os = OsModifiers;
                var release = os & ~KeepMask(os, chord.Modifiers);
                if (release != 0 && (os & ModifierMask.MenuSensitive) != 0) AddMask();
                ReleaseModifiers(release);

                var pressed = ModifierMask.None;
                foreach (var m in chord.Modifiers)
                {
                    if (Satisfied(m, OsModifiers)) continue;
                    var pk = Modifiers.ToPressable(m);
                    Add(pk, true);
                    pressed |= Modifiers.Bit(pk);
                }

                Add(chord.Key, true);
                Flush();
                a = new Active { Kind = Kind.Shortcut, Out = chord.Key, Pressed = pressed, Released = release };
                return true;
            }

            case ActionKind.TypeText:
            case ActionKind.Macro:
            {
                // Release held modifiers so typed text is not interpreted as Ctrl+letter etc.
                _buffer.Clear();
                var os = OsModifiers;
                if ((os & ModifierMask.MenuSensitive) != 0) AddMask();
                ReleaseModifiers(os);
                Flush();
                var token = ++_nextToken;
                if (token == 0) token = ++_nextToken;
                _pendingRestore[token] = os;
                a = new Active { Kind = Kind.Swallowed };
                _output.Dispatch(rule, token);
                return true;
            }

            default:
            {
                a = new Active { Kind = Kind.Swallowed };
                _buffer.Clear();
                MaskIfMenuSensitive();
                Flush();
                if (action.Kind != ActionKind.Disable) _output.Dispatch(rule, 0);
                return true;
            }
        }
    }

    private bool Repeat(ref Active a)
    {
        switch (a.Kind)
        {
            case Kind.Pass:
                // Never let auto-repeat re-press a modifier we deliberately released.
                return Modifiers.IsSidedModifier(a.Logical) && IsReleasedByUs(a.Logical);

            case Kind.Remap:
            case Kind.ChordOut:
            case Kind.Shortcut:
                if (a.Out == KeyCodes.None) return true;
                if (Modifiers.IsSidedModifier(a.Out) && IsReleasedByUs(a.Out)) return true;
                _buffer.Clear();
                Add(a.Out, true);
                Flush();
                return true;

            default:
                return true;
        }
    }

    private bool Up(ref Active a)
    {
        switch (a.Kind)
        {
            case Kind.Pass:
            {
                var k = a.Logical;
                if (Modifiers.IsSidedModifier(k))
                {
                    RemoveLogical(k);
                    if (IsReleasedByUs(k))
                    {
                        ClearReleased(k); // Windows already saw this modifier go up.
                        return true;
                    }

                    if (IsLogicallyHeld(k)) return true; // another key still produces it
                }

                _os[k] = false;
                _injected[k] = false;
                return false;
            }

            case Kind.Remap:
            {
                var k = a.Out;
                if (Modifiers.IsSidedModifier(k))
                {
                    RemoveLogical(k);
                    if (IsReleasedByUs(k))
                    {
                        ClearReleased(k);
                        return true;
                    }

                    if (IsLogicallyHeld(k)) return true;
                }

                _buffer.Clear();
                Add(k, false);
                Flush();
                return true;
            }

            case Kind.ChordOut:
            {
                _buffer.Clear();
                Add(a.Out, false);
                ReleasePressed(a.Pressed);
                Flush();
                return true;
            }

            case Kind.Shortcut:
            {
                _buffer.Clear();
                if (a.Out != KeyCodes.None && _os[a.Out]) Add(a.Out, false);
                ReleasePressed(a.Pressed);
                var restored = Restore(a.Released);
                if ((restored & ModifierMask.MenuSensitive) != 0) AddMask();
                Flush();
                return true;
            }

            default:
                return true;
        }
    }

    private void PassDown(ushort key, ref Active a)
    {
        a = new Active { Kind = Kind.Pass, Logical = key };
        if (Modifiers.IsSidedModifier(key))
        {
            AddLogical(key);
            ClearReleased(key);
        }

        _os[key] = true;
        _injected[key] = false;
    }

    private void ReleaseModifiers(ModifierMask mask)
    {
        foreach (var vk in BitsToKeys(mask))
        {
            Add(vk, false);
            _releasedByUs |= Modifiers.Bit(vk);
        }
    }

    private void ReleasePressed(ModifierMask pressed)
    {
        foreach (var vk in BitsToKeys(pressed).Reverse())
            if (_os[vk] && !IsLogicallyHeld(vk)) Add(vk, false);
    }

    private ModifierMask Restore(ModifierMask released)
    {
        var restored = ModifierMask.None;
        foreach (var vk in BitsToKeys(released))
        {
            if (!IsReleasedByUs(vk) || !IsLogicallyHeld(vk)) continue;
            Add(vk, true);
            restored |= Modifiers.Bit(vk);
        }

        return restored;
    }

    private static ModifierMask KeepMask(ModifierMask os, IReadOnlyList<ushort> outModifiers)
    {
        var keep = ModifierMask.None;
        foreach (var m in outModifiers)
            keep |= Modifiers.IsGenericModifier(m) ? os & Modifiers.FamilyMask(Modifiers.Family(m)) : os & Modifiers.Bit(m);
        return keep;
    }

    private static bool Satisfied(ushort modifier, ModifierMask os) =>
        Modifiers.IsGenericModifier(modifier)
            ? (os & Modifiers.FamilyMask(Modifiers.Family(modifier))) != 0
            : (os & Modifiers.Bit(modifier)) != 0;

    private static IEnumerable<ushort> BitsToKeys(ModifierMask mask)
    {
        var bits = (int)mask;
        for (var i = 0; i < 8; i++)
            if ((bits & (1 << i)) != 0) yield return Modifiers.SidedKeys[i];
    }

    private static int BitIndex(ushort sidedModifier) => BitOperations.TrailingZeroCount((uint)Modifiers.Bit(sidedModifier));

    private void AddLogical(ushort k)
    {
        var i = BitIndex(k);
        if (_logicalCount[i] < byte.MaxValue) _logicalCount[i]++;
    }

    private void RemoveLogical(ushort k)
    {
        var i = BitIndex(k);
        if (_logicalCount[i] > 0) _logicalCount[i]--;
    }

    private bool IsLogicallyHeld(ushort k) => Modifiers.IsSidedModifier(k) && _logicalCount[BitIndex(k)] > 0;

    private bool IsReleasedByUs(ushort k) => (_releasedByUs & Modifiers.Bit(k)) != 0;

    private void ClearReleased(ushort k) => _releasedByUs &= ~Modifiers.Bit(k);

    private void MaskIfMenuSensitive()
    {
        if ((OsModifiers & ModifierMask.MenuSensitive) != 0) AddMask();
    }

    private void AddMask()
    {
        _buffer.Add(new KeyStroke(KeyCodes.MaskKey, true));
        _buffer.Add(new KeyStroke(KeyCodes.MaskKey, false));
    }

    private void Add(ushort key, bool down)
    {
        _buffer.Add(new KeyStroke(key, down));
        _os[key] = down;
        _injected[key] = down;
        if (down && Modifiers.IsSidedModifier(key)) ClearReleased(key);
    }

    private void Flush()
    {
        if (_buffer.Count == 0) return;
        _output.Send(CollectionsMarshal.AsSpan(_buffer));
        _buffer.Clear();
    }
}
