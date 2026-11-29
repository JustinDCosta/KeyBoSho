using System.Text.Json.Serialization;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Storage;

namespace KeyboardStudio.Core.Model;

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>Root settings document persisted to settings.json.</summary>
public sealed class SettingsDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Profile applied when no application-specific profile matches the foreground app.</summary>
    public Guid ActiveProfileId { get; set; }

    /// <summary>Global switch. When false the engine passes every key through untouched.</summary>
    public bool RemappingEnabled { get; set; } = true;

    public bool StartWithWindows { get; set; }

    /// <summary>Run the engine elevated so it can remap keys while administrator windows are focused.</summary>
    public bool RunElevated { get; set; }

    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public List<Profile> Profiles { get; set; } = [];

    public Profile? FindProfile(Guid id) => Profiles.FirstOrDefault(p => p.Id == id);

    public Profile ActiveProfile => FindProfile(ActiveProfileId) ?? Profiles[0];

    public static SettingsDocument CreateDefault()
    {
        var profile = new Profile { Name = "Default" };
        return new SettingsDocument { ActiveProfileId = profile.Id, Profiles = [profile] };
    }

    /// <summary>Repairs structural problems (missing lists, dangling active id) after loading.</summary>
    public void Normalize()
    {
        Profiles ??= [];
        Profiles.RemoveAll(p => p is null);
        if (Profiles.Count == 0) Profiles.Add(new Profile { Name = "Default" });

        var seen = new HashSet<Guid>();
        foreach (var p in Profiles)
        {
            if (p.Id == Guid.Empty || !seen.Add(p.Id)) p.Id = Guid.NewGuid();
            seen.Add(p.Id);
            p.Normalize();
        }

        if (FindProfile(ActiveProfileId) is null) ActiveProfileId = Profiles[0].Id;
    }

    public SettingsDocument Clone() => SettingsSerializer.Deserialize(SettingsSerializer.Serialize(this));
}

public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "Profile";

    public List<KeyRemap> KeyRemaps { get; set; } = [];

    public List<ShortcutRule> Shortcuts { get; set; } = [];

    /// <summary>
    /// Executable names (e.g. "code.exe"). While one of these apps is in the foreground this profile
    /// is applied instead of the active profile.
    /// </summary>
    public List<string> Applications { get; set; } = [];

    /// <summary>
    /// When applied for an application, keep the active profile's mappings that this profile does not override.
    /// </summary>
    public bool IncludeActiveProfile { get; set; } = true;

    [JsonIgnore]
    public bool IsAppSpecific => Applications.Count > 0;

    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Profile" : Name.Trim();
        KeyRemaps ??= [];
        Shortcuts ??= [];
        Applications ??= [];
        KeyRemaps.RemoveAll(r => r is null);
        Shortcuts.RemoveAll(s => s is null || s.Trigger is null || s.Action is null);
        Applications = Applications
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(NormalizeAppName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ids = new HashSet<Guid>();
        foreach (var r in KeyRemaps)
            if (r.Id == Guid.Empty || !ids.Add(r.Id)) { r.Id = Guid.NewGuid(); ids.Add(r.Id); }
        foreach (var s in Shortcuts)
        {
            if (s.Id == Guid.Empty || !ids.Add(s.Id)) { s.Id = Guid.NewGuid(); ids.Add(s.Id); }
            s.Action.Steps ??= [];
        }
    }

    /// <summary>Lower-cases an executable name and strips any directory part.</summary>
    public static string NormalizeAppName(string app)
    {
        var name = app.Trim().Trim('"');
        var slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) name = name[(slash + 1)..];
        return name.ToLowerInvariant();
    }
}

/// <summary>Changes what a physical key does everywhere, including inside combinations.</summary>
public sealed class KeyRemap
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonConverter(typeof(KeyCodeJsonConverter))]
    public ushort From { get; set; }

    /// <summary>The key or key combination produced instead; null disables the key.</summary>
    public KeyChord? To { get; set; }

    public bool Enabled { get; set; } = true;

    [JsonIgnore]
    public bool IsDisabledKey => To is null;
}

/// <summary>Runs an action when an exact key combination is pressed.</summary>
public sealed class ShortcutRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Optional label shown in lists.</summary>
    public string? Name { get; set; }

    public KeyChord Trigger { get; set; } = KeyChord.Single(KeyCodes.None);

    public RuleAction Action { get; set; } = new();

    public bool Enabled { get; set; } = true;
}

public enum ActionKind
{
    /// <summary>Send another key or key combination.</summary>
    SendKeys,

    /// <summary>Swallow the shortcut.</summary>
    Disable,

    /// <summary>Type a piece of text.</summary>
    TypeText,

    /// <summary>Run a sequence of key presses, text and delays.</summary>
    Macro,

    /// <summary>Open an application, file, folder or URL.</summary>
    Launch,

    /// <summary>Make another profile the active profile.</summary>
    SwitchProfile,

    /// <summary>Pause or resume all remapping.</summary>
    ToggleRemapping,
}

public sealed class RuleAction
{
    public ActionKind Kind { get; set; } = ActionKind.SendKeys;

    public KeyChord? Keys { get; set; }

    public string? Text { get; set; }

    public List<MacroStep> Steps { get; set; } = [];

    public string? Target { get; set; }

    public string? Arguments { get; set; }

    public Guid? ProfileId { get; set; }
}

public enum MacroStepKind
{
    /// <summary>Press and release a key or combination.</summary>
    Press,

    /// <summary>Press and hold a key until a later Release step (or the end of the macro).</summary>
    Hold,

    /// <summary>Release a key held by an earlier Hold step.</summary>
    Release,

    /// <summary>Type text.</summary>
    Text,

    /// <summary>Wait for a number of milliseconds.</summary>
    Delay,
}

public sealed class MacroStep
{
    public MacroStepKind Kind { get; set; }

    public KeyChord? Keys { get; set; }

    public string? Text { get; set; }

    public int DelayMs { get; set; }
}
