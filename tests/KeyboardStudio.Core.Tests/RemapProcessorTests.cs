using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;

namespace KeyboardStudio.Core.Tests;

public sealed class RemapProcessorTests
{
    private sealed class FakeOutput : IRemapOutput
    {
        public List<KeyStroke> Sent { get; } = [];
        public List<(ShortcutRule Rule, int Token)> Dispatched { get; } = [];

        public void Send(ReadOnlySpan<KeyStroke> strokes) => Sent.AddRange(strokes.ToArray());

        public void Dispatch(ShortcutRule rule, int token) => Dispatched.Add((rule, token));

        public string Take()
        {
            var s = string.Join(" ", Sent.Select(x => x.ToString()));
            Sent.Clear();
            return s;
        }
    }

    private static (RemapProcessor P, FakeOutput O, Profile Profile) Create(Action<Profile> configure)
    {
        var profile = new Profile { Name = "Test" };
        configure(profile);
        var output = new FakeOutput();
        var p = new RemapProcessor(output) { Profile = CompiledProfile.Compile(profile) };
        return (p, output, profile);
    }

    private static KeyRemap Remap(ushort from, string? to) => new() { From = from, To = to is null ? null : KeyChord.Parse(to) };

    private static ShortcutRule Send(string trigger, string keys) => new()
    {
        Trigger = KeyChord.Parse(trigger),
        Action = new RuleAction { Kind = ActionKind.SendKeys, Keys = KeyChord.Parse(keys) },
    };

    private const string D = "↓";
    private const string U = "↑";

    [Fact]
    public void Unmapped_keys_pass_through_untouched()
    {
        var (p, o, _) = Create(_ => { });
        Assert.False(p.Process(KeyCodes.A, true));
        Assert.False(p.Process(KeyCodes.A, false));
        Assert.Empty(o.Sent);
    }

    [Fact]
    public void Simple_remap_swallows_source_and_injects_target_including_repeats()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.A, "B")));
        Assert.True(p.Process(KeyCodes.A, true));
        Assert.True(p.Process(KeyCodes.A, true)); // auto-repeat
        Assert.True(p.Process(KeyCodes.A, false));
        Assert.Equal($"B{D} B{D} B{U}", o.Take());
    }

    [Fact]
    public void Swap_does_not_chain()
    {
        var (p, o, _) = Create(pr =>
        {
            pr.KeyRemaps.Add(Remap(KeyCodes.A, "B"));
            pr.KeyRemaps.Add(Remap(0x42, "A"));
        });
        p.Process(KeyCodes.A, true);
        p.Process(KeyCodes.A, false);
        p.Process(0x42, true);
        p.Process(0x42, false);
        Assert.Equal($"B{D} B{U} A{D} A{U}", o.Take());
    }

    [Fact]
    public void Disabled_key_is_swallowed_without_output()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.CapsLock, null)));
        Assert.True(p.Process(KeyCodes.CapsLock, true));
        Assert.True(p.Process(KeyCodes.CapsLock, false));
        Assert.Empty(o.Sent);
    }

    [Fact]
    public void Disabled_key_while_win_held_sends_mask_so_start_menu_does_not_open()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.A, null)));
        Assert.False(p.Process(KeyCodes.LeftWin, true));
        Assert.True(p.Process(KeyCodes.A, true));
        Assert.Equal($"VK_0xFF{D} VK_0xFF{U}", o.Take());
    }

    [Fact]
    public void Key_to_combination_presses_and_releases_modifiers()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.F13, "Ctrl+Shift+Escape")));
        p.Process(KeyCodes.F13, true);
        p.Process(KeyCodes.F13, false);
        Assert.Equal($"LeftCtrl{D} LeftShift{D} Escape{D} Escape{U} LeftShift{U} LeftCtrl{U}", o.Take());
    }

    [Fact]
    public void Remap_to_modifier_feeds_shortcut_matching()
    {
        // CapsLock acts as Left Ctrl, and Ctrl+J is a shortcut for Down.
        var (p, o, _) = Create(pr =>
        {
            pr.KeyRemaps.Add(Remap(KeyCodes.CapsLock, "LeftCtrl"));
            pr.Shortcuts.Add(Send("Ctrl+J", "Down"));
        });

        Assert.True(p.Process(KeyCodes.CapsLock, true));
        Assert.Equal($"LeftCtrl{D}", o.Take());

        Assert.True(p.Process(0x4A, true)); // J
        Assert.Equal($"LeftCtrl{U} Down{D}", o.Take());

        Assert.True(p.Process(0x4A, false));
        Assert.Equal($"Down{U} LeftCtrl{D}", o.Take()); // Ctrl restored because CapsLock is still held

        Assert.True(p.Process(KeyCodes.CapsLock, false));
        Assert.Equal($"LeftCtrl{U}", o.Take());
    }

    [Fact]
    public void Shortcut_releasing_trigger_modifier_first_does_not_double_release()
    {
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(Send("Ctrl+J", "Down")));
        Assert.False(p.Process(KeyCodes.LeftCtrl, true));
        Assert.True(p.Process(0x4A, true));
        Assert.Equal($"LeftCtrl{U} Down{D}", o.Take());

        // User lets go of Ctrl before J: Windows already saw Ctrl go up, so the physical release is swallowed.
        Assert.True(p.Process(KeyCodes.LeftCtrl, false));
        Assert.True(p.Process(0x4A, false));
        Assert.Equal($"Down{U}", o.Take());
        Assert.Equal(ModifierMask.None, p.OsModifiers);
    }

    [Fact]
    public void Shortcut_to_shortcut_keeps_shared_modifiers_and_swaps_others()
    {
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(Send("Ctrl+Alt+T", "Ctrl+Shift+T")));
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(KeyCodes.LeftAlt, true);
        Assert.True(p.Process(0x54, true));
        // Alt is menu-sensitive, so the mask key precedes its release.
        Assert.Equal($"VK_0xFF{D} VK_0xFF{U} LeftAlt{U} LeftShift{D} T{D}", o.Take());
        Assert.True(p.Process(0x54, false));
        Assert.Equal($"T{U} LeftShift{U} LeftAlt{D} VK_0xFF{D} VK_0xFF{U}", o.Take());
    }

    [Fact]
    public void Shortcut_matching_is_exact()
    {
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(Send("Ctrl+J", "Down")));
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(KeyCodes.LeftShift, true);
        Assert.False(p.Process(0x4A, true)); // Ctrl+Shift+J is not Ctrl+J
        Assert.Empty(o.Sent);
    }

    [Fact]
    public void Sided_trigger_beats_generic_trigger()
    {
        var (p, o, _) = Create(pr =>
        {
            pr.Shortcuts.Add(Send("Ctrl+K", "F14"));
            pr.Shortcuts.Add(Send("RightCtrl+K", "F15"));
        });
        p.Process(KeyCodes.RightCtrl, true);
        p.Process(0x4B, true);
        Assert.Contains($"F15{D}", o.Take());
        p.Process(0x4B, false);
        p.Process(KeyCodes.RightCtrl, false);
        o.Take();
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(0x4B, true);
        Assert.Contains($"F14{D}", o.Take());
    }

    [Fact]
    public void Bare_key_shortcut_applies_only_without_modifiers()
    {
        var launch = new ShortcutRule
        {
            Trigger = KeyChord.Parse("F5"),
            Action = new RuleAction { Kind = ActionKind.Launch, Target = "notepad.exe" },
        };
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(launch));
        Assert.True(p.Process(0x74, true));
        Assert.True(p.Process(0x74, false));
        Assert.Single(o.Dispatched);

        p.Process(KeyCodes.LeftCtrl, true);
        Assert.False(p.Process(0x74, true)); // Ctrl+F5 passes through
        Assert.Single(o.Dispatched);
    }

    [Fact]
    public void Macro_releases_held_modifiers_and_restores_them_after_completion()
    {
        var rule = new ShortcutRule
        {
            Trigger = KeyChord.Parse("Ctrl+Shift+E"),
            Action = new RuleAction { Kind = ActionKind.TypeText, Text = "hello" },
        };
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(rule));
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(KeyCodes.LeftShift, true);
        Assert.True(p.Process(0x45, true));
        Assert.Equal($"LeftCtrl{U} LeftShift{U}", o.Take());
        var (dispatched, token) = Assert.Single(o.Dispatched);
        Assert.Same(rule, dispatched);
        Assert.NotEqual(0, token);

        Assert.True(p.Process(0x45, false));
        p.CompleteAction(token);
        Assert.Equal($"LeftCtrl{D} LeftShift{D}", o.Take());
    }

    [Fact]
    public void Macro_does_not_restore_modifiers_released_during_the_macro()
    {
        var rule = new ShortcutRule
        {
            Trigger = KeyChord.Parse("Ctrl+E"),
            Action = new RuleAction { Kind = ActionKind.TypeText, Text = "x" },
        };
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(rule));
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(0x45, true);
        p.Process(0x45, false);
        Assert.True(p.Process(KeyCodes.LeftCtrl, false)); // swallowed: Windows already has Ctrl up
        o.Take();
        p.CompleteAction(o.Dispatched[0].Token);
        Assert.Empty(o.Sent);
    }

    [Fact]
    public void Profile_switch_while_key_held_releases_the_original_target()
    {
        var a = new Profile();
        a.KeyRemaps.Add(Remap(KeyCodes.A, "B"));
        var b = new Profile();
        b.KeyRemaps.Add(Remap(KeyCodes.A, "C"));
        var o = new FakeOutput();
        var p = new RemapProcessor(o) { Profile = CompiledProfile.Compile(a) };

        p.Process(KeyCodes.A, true);
        p.Profile = CompiledProfile.Compile(b);
        p.Process(KeyCodes.A, false);
        Assert.Equal($"B{D} B{U}", o.Take());
    }

    [Fact]
    public void Emergency_shortcut_pauses_and_releases_injected_keys()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.CapsLock, "LeftCtrl")));
        var fired = false;
        p.EmergencyStop += () => fired = true;

        p.Process(KeyCodes.CapsLock, true);
        o.Take();
        p.Process(KeyCodes.LeftShift, true);
        p.Process(KeyCodes.RightShift, true);
        Assert.True(p.Process(KeyCodes.Escape, true));
        Assert.True(fired);
        Assert.True(p.Paused);
        Assert.Equal($"LeftCtrl{U}", o.Take());

        // The held CapsLock's release is swallowed (Windows never saw CapsLock go down).
        Assert.True(p.Process(KeyCodes.CapsLock, false));
        Assert.True(p.Process(KeyCodes.Escape, false));
        Assert.False(p.Process(KeyCodes.LeftShift, false));
        Assert.Empty(o.Sent);

        // While paused, keys are not remapped.
        Assert.False(p.Process(KeyCodes.CapsLock, true));
        Assert.False(p.Process(KeyCodes.CapsLock, false));
    }

    [Theory]
    [InlineData(new ushort[] { KeyCodes.Escape, KeyCodes.LeftShift, KeyCodes.RightShift })]
    [InlineData(new ushort[] { KeyCodes.LeftShift, KeyCodes.Escape, KeyCodes.RightShift })]
    [InlineData(new ushort[] { KeyCodes.RightShift, KeyCodes.LeftShift, KeyCodes.Escape })]
    public void Emergency_shortcut_works_in_any_press_order(ushort[] order)
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.Escape, "F13")));
        var fired = 0;
        p.EmergencyStop += () => fired++;
        foreach (var k in order) p.Process(k, true);
        Assert.Equal(1, fired);
        Assert.True(p.Paused);

        foreach (var k in order) p.Process(k, false);
        o.Take();
        Assert.Equal(ModifierMask.None, p.OsModifiers);
    }

    [Fact]
    public void Emergency_shortcut_fires_even_if_an_esc_release_was_lost()
    {
        var (p, _, _) = Create(_ => { });
        var fired = false;
        p.EmergencyStop += () => fired = true;
        p.Process(KeyCodes.Escape, true); // release never arrives (e.g. swallowed elsewhere)
        p.Process(KeyCodes.LeftShift, true);
        p.Process(KeyCodes.RightShift, true);
        Assert.True(fired);
    }

    [Fact]
    public void Emergency_shortcut_does_not_strand_a_shift_windows_already_saw()
    {
        var (p, o, _) = Create(_ => { });
        Assert.False(p.Process(KeyCodes.LeftShift, true));  // passed to Windows
        Assert.False(p.Process(KeyCodes.RightShift, true)); // passed to Windows
        Assert.True(p.Process(KeyCodes.Escape, true));
        Assert.False(p.Process(KeyCodes.LeftShift, true));  // auto-repeat of a key Windows already has down passes
        Assert.False(p.Process(KeyCodes.LeftShift, false)); // but the release still reaches Windows
        Assert.False(p.Process(KeyCodes.RightShift, false));
        Assert.Empty(o.Sent);
    }

    [Fact]
    public void Toggle_rule_still_works_while_paused()
    {
        var toggle = new ShortcutRule
        {
            Trigger = KeyChord.Parse("Ctrl+Alt+F12"),
            Action = new RuleAction { Kind = ActionKind.ToggleRemapping },
        };
        var (p, o, _) = Create(pr => pr.Shortcuts.Add(toggle));
        p.SetPaused(true);
        p.Process(KeyCodes.LeftCtrl, true);
        p.Process(KeyCodes.LeftAlt, true);
        Assert.True(p.Process(KeyCodes.F12, true));
        Assert.Single(o.Dispatched);
    }

    [Fact]
    public void Forget_reset_clears_state_so_next_press_is_fresh()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.A, "B")));
        p.Process(KeyCodes.A, true);
        p.Reset(ResetMode.Forget);
        Assert.Equal($"B{D} B{U}", o.Take());
        Assert.False(p.Process(KeyCodes.A, false)); // unknown release passes through
        Assert.True(p.Process(KeyCodes.A, true));
        Assert.Equal($"B{D}", o.Take());
    }

    [Fact]
    public void Two_sources_of_same_modifier_keep_it_down_until_both_released()
    {
        var (p, o, _) = Create(pr => pr.KeyRemaps.Add(Remap(KeyCodes.CapsLock, "LeftCtrl")));
        Assert.False(p.Process(KeyCodes.LeftCtrl, true));
        Assert.True(p.Process(KeyCodes.CapsLock, true));
        Assert.True(p.Process(KeyCodes.LeftCtrl, false)); // CapsLock still holds Ctrl
        Assert.True(p.Process(KeyCodes.CapsLock, false));
        Assert.Equal($"LeftCtrl{D} LeftCtrl{U}", o.Take());
    }

    [Fact]
    public void Inherited_profile_applies_underneath_app_profile()
    {
        var baseProfile = new Profile();
        baseProfile.KeyRemaps.Add(Remap(KeyCodes.A, "B"));
        baseProfile.KeyRemaps.Add(Remap(KeyCodes.CapsLock, null));
        var app = new Profile();
        app.KeyRemaps.Add(Remap(KeyCodes.A, "C"));

        var compiled = CompiledProfile.Compile(app, baseProfile);
        Assert.True(compiled.TryGetRemap(KeyCodes.A, out var a));
        Assert.Equal(KeyChord.Parse("C"), a);
        Assert.True(compiled.TryGetRemap(KeyCodes.CapsLock, out var caps));
        Assert.Null(caps);
    }

    [Fact]
    public void Invalid_entries_are_skipped_during_compilation()
    {
        var profile = new Profile();
        profile.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Ctrl, To = KeyChord.Parse("A") }); // generic source
        profile.KeyRemaps.Add(new KeyRemap { From = KeyCodes.A, To = KeyChord.Parse("B"), Enabled = false });
        profile.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+Shift"), Action = new RuleAction { Kind = ActionKind.Disable } });
        profile.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+M"), Action = new RuleAction { Kind = ActionKind.TypeText, Text = "" } });
        var c = CompiledProfile.Compile(profile);
        Assert.Equal(0, c.RemapCount);
        Assert.Equal(0, c.ShortcutCount);
    }
}
