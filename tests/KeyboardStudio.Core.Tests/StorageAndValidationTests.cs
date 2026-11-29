using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Core.Validation;

namespace KeyboardStudio.Core.Tests;

public sealed class StorageAndValidationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ks-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static SettingsDocument Sample()
    {
        var doc = SettingsDocument.CreateDefault();
        var p = doc.Profiles[0];
        p.KeyRemaps.Add(new KeyRemap { From = KeyCodes.CapsLock, To = KeyChord.Parse("LeftCtrl") });
        p.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Apps, To = null });
        p.Shortcuts.Add(new ShortcutRule
        {
            Trigger = KeyChord.Parse("Ctrl+Shift+K"),
            Action = new RuleAction
            {
                Kind = ActionKind.Macro,
                Steps =
                [
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Ctrl+C") },
                    new MacroStep { Kind = MacroStepKind.Delay, DelayMs = 50 },
                    new MacroStep { Kind = MacroStepKind.Text, Text = "ok" },
                ],
            },
        });
        return doc;
    }

    [Fact]
    public void Chord_round_trips_through_text()
    {
        var chord = KeyChord.Parse("shift+ctrl+K");
        Assert.Equal("Ctrl+Shift+K", chord.ToId());
        Assert.Equal("Ctrl + Shift + K", chord.ToString());
        Assert.Equal(chord, KeyChord.Parse(chord.ToId()));
        Assert.False(KeyChord.TryParse("Ctrl+Nope", out _));
    }

    [Fact]
    public void Settings_round_trip_with_readable_key_names()
    {
        var doc = Sample();
        var json = SettingsSerializer.Serialize(doc);
        Assert.Contains("\"from\": \"CapsLock\"", json);
        Assert.Contains("\"to\": \"LeftCtrl\"", json);
        Assert.Contains("\"trigger\": \"Ctrl+Shift+K\"", json);

        var back = SettingsSerializer.Deserialize(json);
        Assert.Equal(doc.ActiveProfileId, back.ActiveProfileId);
        Assert.Equal(KeyCodes.CapsLock, back.Profiles[0].KeyRemaps[0].From);
        Assert.Null(back.Profiles[0].KeyRemaps[1].To);
        Assert.Equal(3, back.Profiles[0].Shortcuts[0].Action.Steps.Count);
    }

    [Fact]
    public void Store_saves_atomically_and_recovers_from_corruption()
    {
        var store = new SettingsStore(_dir);
        Assert.Equal(LoadStatus.CreatedDefault, store.Load().Status);

        var doc = Sample();
        store.Save(doc);
        doc.Profiles[0].Name = "Second save";
        store.Save(doc);
        Assert.True(File.Exists(store.BackupPath));

        File.WriteAllText(store.FilePath, "{ this is not json");
        var result = store.Load();
        Assert.Equal(LoadStatus.RecoveredFromBackup, result.Status);
        Assert.Equal("Second save", result.Document.Profiles[0].Name); // the latest good version
        Assert.Single(Directory.GetFiles(_dir, "settings.corrupt-*.json"));
    }

    [Fact]
    public void Store_update_is_read_modify_write()
    {
        var store = new SettingsStore(_dir);
        store.Save(Sample());
        store.Update(d => d.RemappingEnabled = false);
        var loaded = store.Load().Document;
        Assert.False(loaded.RemappingEnabled);
        Assert.Equal(2, loaded.Profiles[0].KeyRemaps.Count);
    }

    [Fact]
    public void Normalize_repairs_dangling_active_profile_and_duplicate_ids()
    {
        var doc = new SettingsDocument
        {
            ActiveProfileId = Guid.NewGuid(),
            Profiles = [new Profile { Name = " A ", Applications = ["C:\\Tools\\Code.EXE", "code.exe"] }],
        };
        doc.Profiles.Add(new Profile { Id = doc.Profiles[0].Id, Name = "B" });
        doc.Normalize();
        Assert.Equal(doc.Profiles[0].Id, doc.ActiveProfileId);
        Assert.NotEqual(doc.Profiles[0].Id, doc.Profiles[1].Id);
        Assert.Equal("A", doc.Profiles[0].Name);
        Assert.Equal(["code.exe"], doc.Profiles[0].Applications);
    }

    [Fact]
    public void Export_then_import_assigns_new_ids_and_fixes_profile_references()
    {
        var source = Sample();
        var gaming = new Profile { Name = "Gaming" };
        source.Profiles.Add(gaming);
        source.Profiles[0].Shortcuts.Add(new ShortcutRule
        {
            Trigger = KeyChord.Parse("Ctrl+Alt+G"),
            Action = new RuleAction { Kind = ActionKind.SwitchProfile, ProfileId = gaming.Id },
        });

        var json = ProfileExchange.Export(source.Profiles);
        var target = SettingsDocument.CreateDefault();
        var result = ProfileExchange.Import(json, target);

        Assert.Equal(2, result.Imported.Count);
        Assert.Equal(3, target.Profiles.Count);
        Assert.Equal("Default (2)", result.Imported[0].Name);
        var newGaming = result.Imported[1];
        Assert.NotEqual(gaming.Id, newGaming.Id);
        var switchRule = result.Imported[0].Shortcuts.Single(s => s.Action.Kind == ActionKind.SwitchProfile);
        Assert.Equal(newGaming.Id, switchRule.Action.ProfileId);
    }

    [Fact]
    public void Import_rejects_garbage()
    {
        var target = SettingsDocument.CreateDefault();
        Assert.Throws<InvalidDataException>(() => ProfileExchange.Import("not json", target));
        Assert.Throws<InvalidDataException>(() => ProfileExchange.Import("{\"format\":\"other\"}", target));
        Assert.Throws<InvalidDataException>(() => ProfileExchange.Import("{\"profiles\":[]}", target));
    }

    [Fact]
    public void Validator_reports_conflicts_and_essential_keys()
    {
        var doc = SettingsDocument.CreateDefault();
        var p = doc.Profiles[0];
        p.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Escape, To = null });
        p.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Escape, To = KeyChord.Parse("A") });
        p.KeyRemaps.Add(new KeyRemap { From = 0x4A, To = KeyChord.Parse("K") });
        p.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+J"), Action = new RuleAction { Kind = ActionKind.Disable } });
        p.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+J"), Action = new RuleAction { Kind = ActionKind.Disable } });
        p.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+Alt+Delete"), Action = new RuleAction { Kind = ActionKind.Disable } });
        p.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+M"), Action = new RuleAction { Kind = ActionKind.Macro } });

        var issues = ProfileValidator.Validate(doc, p);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("remapped more than once"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("assigned more than once"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("Ctrl + Alt + Delete"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("no steps"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("can never be pressed"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("No key produces Esc"));
    }

    [Fact]
    public void Essential_key_is_fine_when_another_key_produces_it()
    {
        var remaps = new[]
        {
            new KeyRemap { From = KeyCodes.Escape, To = KeyChord.Parse("Backtick") },
            new KeyRemap { From = KeyCodes.Oem3, To = KeyChord.Parse("Escape") },
        };
        Assert.Empty(ProfileValidator.EssentialKeyWarnings(remaps));
    }

    [Fact]
    public void Resolver_prefers_app_profile_and_layers_active_profile()
    {
        var doc = SettingsDocument.CreateDefault();
        var code = new Profile { Name = "Code", Applications = ["code.exe"] };
        doc.Profiles.Add(code);

        var r = ProfileResolver.Resolve(doc, "Code.exe");
        Assert.Same(code, r.Primary);
        Assert.Same(doc.Profiles[0], r.Inherited);
        Assert.Equal("code.exe", r.MatchedApp);

        code.IncludeActiveProfile = false;
        Assert.Null(ProfileResolver.Resolve(doc, "code.exe").Inherited);
        Assert.Same(doc.Profiles[0], ProfileResolver.Resolve(doc, "notepad.exe").Primary);
    }

    [Fact]
    public void Modifier_requirement_overlap_rules()
    {
        var generic = ModifierRequirement.From([KeyCodes.Ctrl]);
        var left = ModifierRequirement.From([KeyCodes.LeftCtrl]);
        var right = ModifierRequirement.From([KeyCodes.RightCtrl]);
        var none = ModifierRequirement.From([]);
        Assert.True(generic.Overlaps(left));
        Assert.False(left.Overlaps(right));
        Assert.False(none.Overlaps(generic));
        Assert.True(left.Matches(ModifierMask.LeftCtrl));
        Assert.False(left.Matches(ModifierMask.AnyCtrl));
        Assert.True(generic.Matches(ModifierMask.AnyCtrl));
        Assert.False(generic.Matches(ModifierMask.LeftCtrl | ModifierMask.LeftShift));
    }
}
