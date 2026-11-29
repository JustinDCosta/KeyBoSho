using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;

namespace KeyboardStudio.Core.Validation;

public enum IssueSeverity
{
    Warning,
    Error,
}

/// <param name="ItemId">Id of the remap or shortcut the issue refers to, if any.</param>
public sealed record ValidationIssue(IssueSeverity Severity, string Message, Guid? ItemId = null);

/// <summary>
/// Detects conflicts and risky configurations. Errors mark entries the engine will skip;
/// warnings describe entries that work but may surprise the user.
/// </summary>
public static class ProfileValidator
{
    public const int MaxMacroSteps = 500;
    public const int MaxMacroDurationMs = 60_000;
    public const int MaxTextLength = 10_000;

    /// <summary>Keys whose loss would make the keyboard hard to use.</summary>
    private static readonly (string Name, ushort[] Keys)[] s_essentials =
    [
        ("Esc", [KeyCodes.Escape]),
        ("Enter", [KeyCodes.Enter, KeyCodes.NumpadEnter]),
        ("Backspace", [KeyCodes.Backspace]),
        ("Tab", [KeyCodes.Tab]),
        ("Space", [KeyCodes.SpaceBar]),
        ("Ctrl", [KeyCodes.LeftCtrl, KeyCodes.RightCtrl]),
        ("Shift", [KeyCodes.LeftShift, KeyCodes.RightShift]),
        ("Alt", [KeyCodes.LeftAlt, KeyCodes.RightAlt]),
    ];

    public static IReadOnlyList<ValidationIssue> Validate(SettingsDocument doc, Profile profile)
    {
        var issues = new List<ValidationIssue>();
        ValidateRemaps(profile, issues);
        ValidateShortcuts(doc, profile, issues);
        issues.AddRange(EssentialKeyWarnings(profile.KeyRemaps.Where(r => r.Enabled)));
        ValidateApplications(doc, profile, issues);
        return issues;
    }

    /// <summary>Warnings for essential keys that would no longer be reachable with these remaps.</summary>
    public static IEnumerable<ValidationIssue> EssentialKeyWarnings(IEnumerable<KeyRemap> remaps)
    {
        var list = remaps.ToList();
        var remappedAway = list.Select(r => r.From).ToHashSet();
        var produced = list.Where(r => r.To is not null && !r.To.HasModifiers)
            .Select(r => Modifiers.ToPressable(r.To!.Key))
            .ToHashSet();

        foreach (var (name, keys) in s_essentials)
        {
            var available = keys.Any(k => !remappedAway.Contains(k) || produced.Contains(k));
            if (available) continue;
            var culprit = list.FirstOrDefault(r => keys.Contains(r.From));
            yield return new ValidationIssue(IssueSeverity.Warning,
                $"No key produces {name} any more. Make sure you can still use your keyboard, or press Left Shift + Right Shift + Esc to pause remapping.",
                culprit?.Id);
        }
    }

    /// <summary>Returns a description if the trigger is reserved by Windows and cannot be intercepted.</summary>
    public static string? ReservedTriggerReason(KeyChord trigger)
    {
        var families = trigger.Modifiers.Select(Modifiers.Family).ToHashSet();
        if (trigger.Key == KeyCodes.Delete && families.SetEquals([ModifierFamily.Ctrl, ModifierFamily.Alt]))
            return "Windows reserves Ctrl + Alt + Delete; no application can intercept it.";
        if (trigger.Key == 0x4C /* L */ && families.SetEquals([ModifierFamily.Win]))
            return "Windows handles Win + L (lock) before applications see it.";
        return null;
    }

    private static void ValidateRemaps(Profile profile, List<ValidationIssue> issues)
    {
        var seen = new Dictionary<ushort, KeyRemap>();
        foreach (var r in profile.KeyRemaps)
        {
            if (!CompiledProfile.IsValidSource(r.From))
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, $"\"{KeyCatalog.NameOf(r.From)}\" cannot be remapped; pick a specific key.", r.Id));
                continue;
            }

            if (r.To is not null && CompiledProfile.NormalizeOutput(r.To) is null)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, $"The target of {KeyCatalog.NameOf(r.From)} is not a valid key combination.", r.Id));
                continue;
            }

            if (!r.Enabled) continue;

            if (seen.TryGetValue(r.From, out _))
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, $"{KeyCatalog.NameOf(r.From)} is remapped more than once; only the first remap applies.", r.Id));
                continue;
            }

            seen[r.From] = r;
            if (r.To is not null && !r.To.HasModifiers && Modifiers.ToPressable(r.To.Key) == r.From)
                issues.Add(new ValidationIssue(IssueSeverity.Warning, $"{KeyCatalog.NameOf(r.From)} is remapped to itself and has no effect.", r.Id));
        }
    }

    private static void ValidateShortcuts(SettingsDocument doc, Profile profile, List<ValidationIssue> issues)
    {
        var enabledRemaps = profile.KeyRemaps.Where(r => r.Enabled && CompiledProfile.IsValidSource(r.From)).ToList();
        var accepted = new List<(ShortcutRule Rule, ModifierRequirement Req)>();

        foreach (var s in profile.Shortcuts)
        {
            if (!CompiledProfile.IsValidTrigger(s.Trigger))
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, "A shortcut needs one non-modifier key, optionally combined with Ctrl, Shift, Alt or Win.", s.Id));
                continue;
            }

            if (ReservedTriggerReason(s.Trigger) is { } reserved)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, reserved, s.Id));
                continue;
            }

            foreach (var problem in ActionProblems(doc, s.Action))
                issues.Add(new ValidationIssue(IssueSeverity.Error, $"{s.Trigger}: {problem}", s.Id));

            if (!s.Enabled) continue;

            var req = ModifierRequirement.From(s.Trigger.Modifiers);
            foreach (var (other, otherReq) in accepted)
            {
                if (other.Trigger.Key != s.Trigger.Key || !req.Overlaps(otherReq)) continue;
                if (req.Equals(otherReq))
                    issues.Add(new ValidationIssue(IssueSeverity.Error, $"{s.Trigger} is assigned more than once; only the first assignment applies.", s.Id));
                else
                    issues.Add(new ValidationIssue(IssueSeverity.Warning, $"{s.Trigger} overlaps with {other.Trigger}; the more specific one wins.", s.Id));
                break;
            }

            accepted.Add((s, req));

            var key = s.Trigger.Key;
            var keyRemappedAway = enabledRemaps.Any(r => r.From == key);
            var keyProduced = enabledRemaps.Any(r => r.To is not null && !r.To.HasModifiers && r.To.Key == key);
            if (keyRemappedAway && !keyProduced)
                issues.Add(new ValidationIssue(IssueSeverity.Warning,
                    $"{s.Trigger} can never be pressed because {KeyCatalog.NameOf(key)} is remapped. Shortcuts match keys after remapping.", s.Id));
        }
    }

    public static IEnumerable<string> ActionProblems(SettingsDocument doc, RuleAction action)
    {
        switch (action.Kind)
        {
            case ActionKind.SendKeys:
                if (action.Keys is null || CompiledProfile.NormalizeOutput(action.Keys) is null)
                    yield return "choose the keys to send.";
                break;
            case ActionKind.TypeText:
                if (string.IsNullOrEmpty(action.Text)) yield return "enter the text to type.";
                else if (action.Text.Length > MaxTextLength) yield return $"text is longer than {MaxTextLength:N0} characters.";
                break;
            case ActionKind.Macro:
                foreach (var p in MacroProblems(action.Steps)) yield return p;
                break;
            case ActionKind.Launch:
                if (string.IsNullOrWhiteSpace(action.Target)) yield return "choose an app, file or URL to open.";
                break;
            case ActionKind.SwitchProfile:
                if (action.ProfileId is not Guid id || doc.FindProfile(id) is null) yield return "choose the profile to switch to.";
                break;
        }
    }

    public static IEnumerable<string> MacroProblems(IReadOnlyList<MacroStep>? steps)
    {
        if (steps is null || steps.Count == 0)
        {
            yield return "the macro has no steps.";
            yield break;
        }

        if (steps.Count > MaxMacroSteps) yield return $"a macro can have at most {MaxMacroSteps} steps.";
        var total = 0L;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var n = i + 1;
            switch (step.Kind)
            {
                case MacroStepKind.Press:
                case MacroStepKind.Hold:
                case MacroStepKind.Release:
                    if (step.Keys is null || CompiledProfile.NormalizeOutput(step.Keys) is null) yield return $"step {n} needs a key.";
                    break;
                case MacroStepKind.Text:
                    if (string.IsNullOrEmpty(step.Text)) yield return $"step {n} has no text.";
                    else if (step.Text.Length > MaxTextLength) yield return $"step {n} text is too long.";
                    break;
                case MacroStepKind.Delay:
                    if (step.DelayMs is < 1 or > MaxMacroDurationMs) yield return $"step {n} delay must be between 1 and {MaxMacroDurationMs:N0} ms.";
                    else total += step.DelayMs;
                    break;
            }
        }

        if (total > MaxMacroDurationMs) yield return $"delays add up to more than {MaxMacroDurationMs / 1000} seconds.";
    }

    private static void ValidateApplications(SettingsDocument doc, Profile profile, List<ValidationIssue> issues)
    {
        foreach (var app in profile.Applications)
        {
            if (!app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                issues.Add(new ValidationIssue(IssueSeverity.Warning, $"\"{app}\" does not look like an executable name (for example notepad.exe)."));

            var owner = doc.Profiles.FirstOrDefault(p => p.Applications.Contains(app, StringComparer.OrdinalIgnoreCase));
            if (owner is not null && owner.Id != profile.Id)
                issues.Add(new ValidationIssue(IssueSeverity.Warning, $"{app} is also assigned to \"{owner.Name}\", which takes precedence."));
        }
    }
}
