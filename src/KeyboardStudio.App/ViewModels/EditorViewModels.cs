using System.Collections.ObjectModel;
using System.IO;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.App.Services;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;
using KeyboardStudio.Core.Validation;
using KeyboardStudio.Platform.OS;
using Microsoft.Win32;

namespace KeyboardStudio.App.ViewModels;

public enum RemapTargetMode
{
    Key,
    Combination,
    Disabled,
}

/// <summary>Add/edit dialog for a key remap.</summary>
public sealed class RemapEditorViewModel : DialogViewModel
{
    private readonly Profile _profile;
    private readonly KeyRemap? _original;
    private KeyChord? _from;
    private KeyChord? _targetKey;
    private KeyChord? _targetChord;
    private RemapTargetMode _mode;
    private bool _acknowledged;
    private string? _error;
    private IReadOnlyList<string> _warnings = [];

    public RemapEditorViewModel(Profile profile, KeyRemap? existing, ushort? presetFrom = null)
    {
        _profile = profile;
        _original = existing;
        Title = existing is null ? "Add key remap" : "Edit key remap";
        PrimaryText = existing is null ? "Add" : "Save";
        Width = 520;

        var from = existing?.From ?? presetFrom;
        _from = from is ushort f ? KeyChord.Single(f) : null;
        if (existing is not null)
        {
            if (existing.To is null) _mode = RemapTargetMode.Disabled;
            else if (existing.To.HasModifiers) { _mode = RemapTargetMode.Combination; _targetChord = existing.To; }
            else { _mode = RemapTargetMode.Key; _targetKey = existing.To; }
        }

        Revalidate();
    }

    public override object? Body => this;

    public KeyChord? From { get => _from; set { if (Set(ref _from, value)) Revalidate(); } }

    public KeyChord? TargetKey { get => _targetKey; set { if (Set(ref _targetKey, value)) Revalidate(); } }

    public KeyChord? TargetChord { get => _targetChord; set { if (Set(ref _targetChord, value)) Revalidate(); } }

    public RemapTargetMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            OnPropertyChanged(nameof(IsKeyMode));
            OnPropertyChanged(nameof(IsChordMode));
            Revalidate();
        }
    }

    public bool IsKeyMode => Mode == RemapTargetMode.Key;

    public bool IsChordMode => Mode == RemapTargetMode.Combination;

    public string? Error { get => _error; private set => Set(ref _error, value); }

    public IReadOnlyList<string> Warnings { get => _warnings; private set { Set(ref _warnings, value); OnPropertyChanged(nameof(HasWarnings)); } }

    public bool HasWarnings => _warnings.Count > 0;

    public bool Acknowledged { get => _acknowledged; set { if (Set(ref _acknowledged, value)) Revalidate(); } }

    public KeyChord? Target => Mode switch
    {
        RemapTargetMode.Key => TargetKey,
        RemapTargetMode.Combination => TargetChord,
        _ => null,
    };

    private void Revalidate()
    {
        string? error = null;
        var warnings = new List<string>();
        var from = _from?.Key;

        if (from is null) error = "Choose the key to remap.";
        else if (!CompiledProfile.IsValidSource(from.Value)) error = "This key cannot be remapped.";
        else if (_profile.KeyRemaps.Any(r => r != _original && r.From == from)) error = $"{Display.KeyName(from.Value)} is already remapped in this profile.";
        else if (Mode != RemapTargetMode.Disabled && Target is null) error = Mode == RemapTargetMode.Key ? "Choose the key to send." : "Choose the combination to send.";
        else if (Mode == RemapTargetMode.Key && Target is not null && Modifiers.ToPressable(Target.Key) == from) error = "A key cannot be remapped to itself.";

        if (error is null && from is ushort source)
        {
            var simulated = _profile.KeyRemaps.Where(r => r != _original && r.Enabled).ToList();
            simulated.Add(new KeyRemap { From = source, To = Target });
            warnings.AddRange(ProfileValidator.EssentialKeyWarnings(simulated).Select(w => w.Message));
            var shortcuts = _profile.Shortcuts.Where(s => s.Enabled && s.Trigger.Key == source).ToList();
            if (shortcuts.Count > 0 && !simulated.Any(r => r.To is { HasModifiers: false } t && t.Key == source))
                warnings.Add($"{Display.Plural(shortcuts.Count, "shortcut")} using {Display.KeyName(source)} will stop working, because shortcuts match keys after remapping.");
        }

        Error = error;
        Warnings = warnings;
        CanAccept = error is null && (warnings.Count == 0 || Acknowledged);
    }

    public KeyRemap Build() => new()
    {
        Id = _original?.Id ?? Guid.NewGuid(),
        From = _from!.Key,
        To = Target,
        Enabled = _original?.Enabled ?? true,
    };
}

public sealed class MacroStepViewModel : ObservableObject
{
    private KeyChord? _keys;
    private string _text = "";
    private int _delayMs = 100;

    public MacroStepViewModel(MacroStepKind kind) => Kind = kind;

    public MacroStepKind Kind { get; }

    public string KindName => Kind switch
    {
        MacroStepKind.Press => "Press",
        MacroStepKind.Hold => "Hold down",
        MacroStepKind.Release => "Release",
        MacroStepKind.Text => "Type text",
        MacroStepKind.Delay => "Wait",
        _ => Kind.ToString(),
    };

    public string Glyph => Kind switch
    {
        MacroStepKind.Press => Display.Glyphs.Keyboard,
        MacroStepKind.Hold => Display.Glyphs.Down,
        MacroStepKind.Release => Display.Glyphs.Up,
        MacroStepKind.Text => Display.Glyphs.Text,
        _ => Display.Glyphs.Clock,
    };

    public bool UsesKeys => Kind is MacroStepKind.Press or MacroStepKind.Hold or MacroStepKind.Release;
    public bool UsesText => Kind == MacroStepKind.Text;
    public bool UsesDelay => Kind == MacroStepKind.Delay;

    public KeyChord? Keys { get => _keys; set { if (Set(ref _keys, value)) Changed?.Invoke(); } }
    public string Text { get => _text; set { if (Set(ref _text, value)) Changed?.Invoke(); } }
    public int DelayMs { get => _delayMs; set { if (Set(ref _delayMs, value)) Changed?.Invoke(); } }

    public event Action? Changed;

    public static MacroStepViewModel From(MacroStep step) => new(step.Kind) { _keys = step.Keys, _text = step.Text ?? "", _delayMs = step.DelayMs <= 0 ? 100 : step.DelayMs };

    public MacroStep Build() => Kind switch
    {
        MacroStepKind.Text => new MacroStep { Kind = Kind, Text = Text },
        MacroStepKind.Delay => new MacroStep { Kind = Kind, DelayMs = DelayMs },
        _ => new MacroStep { Kind = Kind, Keys = Keys },
    };
}

public sealed record ProfileChoice(Guid Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record ActionChoice(ActionKind Kind, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Add/edit dialog for a shortcut rule.</summary>
public sealed class ShortcutEditorViewModel : DialogViewModel
{
    private readonly SettingsDocument _settings;
    private readonly Profile _profile;
    private readonly ShortcutRule? _original;
    private KeyChord? _trigger;
    private string _name = "";
    private ActionChoice _action;
    private KeyChord? _keys;
    private string _text = "";
    private string _target = "";
    private string _arguments = "";
    private ProfileChoice? _profileChoice;
    private string? _error;
    private string? _warning;

    public ShortcutEditorViewModel(SettingsDocument settings, Profile profile, ShortcutRule? existing, KeyChord? presetTrigger = null)
    {
        _settings = settings;
        _profile = profile;
        _original = existing;
        Title = existing is null ? "Add shortcut" : "Edit shortcut";
        PrimaryText = existing is null ? "Add" : "Save";
        Width = 600;

        Actions = Enum.GetValues<ActionKind>().Select(k => new ActionChoice(k, Display.ActionKindName(k))).ToList();
        Profiles = settings.Profiles.Select(p => new ProfileChoice(p.Id, p.Name)).ToList();
        _action = Actions[0];

        _trigger = existing?.Trigger ?? presetTrigger;
        if (existing is not null)
        {
            _name = existing.Name ?? "";
            var a = existing.Action;
            _action = Actions.First(x => x.Kind == a.Kind);
            _keys = a.Keys;
            _text = a.Text ?? "";
            _target = a.Target ?? "";
            _arguments = a.Arguments ?? "";
            _profileChoice = Profiles.FirstOrDefault(p => p.Id == a.ProfileId);
            foreach (var s in a.Steps) AddStep(MacroStepViewModel.From(s));
        }

        Steps.CollectionChanged += (_, _) => Revalidate();
        AddStepCommand = new RelayCommand(p =>
        {
            if (p is MacroStepKind kind) AddStep(new MacroStepViewModel(kind));
        });
        RemoveStepCommand = new RelayCommand(p =>
        {
            if (p is MacroStepViewModel s) Steps.Remove(s);
        });
        MoveUpCommand = new RelayCommand(p => Move(p as MacroStepViewModel, -1));
        MoveDownCommand = new RelayCommand(p => Move(p as MacroStepViewModel, 1));
        BrowseCommand = new RelayCommand(Browse);
        Revalidate();
    }

    public override object? Body => this;

    public IReadOnlyList<ActionChoice> Actions { get; }

    public IReadOnlyList<ProfileChoice> Profiles { get; }

    public ObservableCollection<MacroStepViewModel> Steps { get; } = [];

    public IReadOnlyList<MacroStepKind> StepKinds { get; } = Enum.GetValues<MacroStepKind>();

    public RelayCommand AddStepCommand { get; }
    public RelayCommand RemoveStepCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand BrowseCommand { get; }

    public KeyChord? Trigger { get => _trigger; set { if (Set(ref _trigger, value)) Revalidate(); } }
    public string Name { get => _name; set => Set(ref _name, value); }

    public ActionChoice Action
    {
        get => _action;
        set
        {
            if (value is null || !Set(ref _action, value)) return;
            OnPropertyChanged(nameof(Kind));
            Revalidate();
        }
    }

    public ActionKind Kind => _action.Kind;

    public KeyChord? Keys { get => _keys; set { if (Set(ref _keys, value)) Revalidate(); } }
    public string Text { get => _text; set { if (Set(ref _text, value)) Revalidate(); } }
    public string Target { get => _target; set { if (Set(ref _target, value)) Revalidate(); } }
    public string Arguments { get => _arguments; set => Set(ref _arguments, value); }
    public ProfileChoice? ProfileChoice { get => _profileChoice; set { if (Set(ref _profileChoice, value)) Revalidate(); } }

    public string? Error { get => _error; private set => Set(ref _error, value); }
    public string? Warning { get => _warning; private set => Set(ref _warning, value); }

    private void AddStep(MacroStepViewModel step)
    {
        step.Changed += Revalidate;
        Steps.Add(step);
    }

    private void Move(MacroStepViewModel? step, int delta)
    {
        if (step is null) return;
        var i = Steps.IndexOf(step);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Steps.Count) return;
        Steps.Move(i, j);
    }

    private void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an app or file to open",
            Filter = "Programs (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) Target = dialog.FileName;
    }

    private void Revalidate()
    {
        string? error = null;
        string? warning = null;
        if (_trigger is null) error = "Press Record and type the shortcut, or pick the keys.";
        else if (!CompiledProfile.IsValidTrigger(_trigger)) error = "A shortcut needs one regular key, optionally with Ctrl, Shift, Alt or Win.";
        else if (ProfileValidator.ReservedTriggerReason(_trigger) is { } reserved) error = reserved;
        else
        {
            var req = ModifierRequirement.From(_trigger.Modifiers);
            foreach (var other in _profile.Shortcuts.Where(s => s != _original && s.Trigger.Key == _trigger.Key))
            {
                var otherReq = ModifierRequirement.From(other.Trigger.Modifiers);
                if (req.Equals(otherReq)) { error = $"{Display.ChordText(_trigger)} is already used in this profile."; break; }
                if (req.Overlaps(otherReq)) warning = $"Overlaps with {Display.ChordText(other.Trigger)}; the more specific shortcut wins.";
            }

            if (error is null)
            {
                var problems = ProfileValidator.ActionProblems(_settings, BuildAction()).ToList();
                if (problems.Count > 0) error = char.ToUpperInvariant(problems[0][0]) + problems[0][1..];
            }

            var remapped = _profile.KeyRemaps.Any(r => r.Enabled && r.From == _trigger.Key) &&
                           !_profile.KeyRemaps.Any(r => r.Enabled && r.To is { HasModifiers: false } t && t.Key == _trigger.Key);
            if (error is null && remapped)
                warning = $"{Display.KeyName(_trigger.Key)} is remapped in this profile, so this shortcut can't be pressed. Shortcuts match keys after remapping.";
        }

        Error = error;
        Warning = warning;
        CanAccept = error is null;
    }

    private RuleAction BuildAction() => Kind switch
    {
        ActionKind.SendKeys => new RuleAction { Kind = Kind, Keys = Keys },
        ActionKind.TypeText => new RuleAction { Kind = Kind, Text = Text },
        ActionKind.Macro => new RuleAction { Kind = Kind, Steps = Steps.Select(s => s.Build()).ToList() },
        ActionKind.Launch => new RuleAction { Kind = Kind, Target = Target.Trim(), Arguments = string.IsNullOrWhiteSpace(Arguments) ? null : Arguments.Trim() },
        ActionKind.SwitchProfile => new RuleAction { Kind = Kind, ProfileId = ProfileChoice?.Id },
        _ => new RuleAction { Kind = Kind },
    };

    public ShortcutRule Build() => new()
    {
        Id = _original?.Id ?? Guid.NewGuid(),
        Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
        Trigger = _trigger!,
        Action = BuildAction(),
        Enabled = _original?.Enabled ?? true,
    };
}

public sealed record RunningApp(string Name, string? Title, string? Path)
{
    public override string ToString() => Name;
}

/// <summary>Picks an executable for automatic profile activation.</summary>
public sealed class AppPickerViewModel : DialogViewModel
{
    private string _appName = "";
    private RunningApp? _selected;

    public AppPickerViewModel()
    {
        Title = "Add an app";
        PrimaryText = "Add";
        Width = 520;
        Apps = ProcessInfo.RunningApps()
            .Where(a => a.Name is not ("keyboardstudio.exe" or "keyboardstudio.engine.exe" or "explorer.exe"))
            .Select(a => new RunningApp(a.Name, a.Title, a.Path))
            .ToList();
        BrowseCommand = new RelayCommand(Browse);
        CanAccept = false;
    }

    public override object? Body => this;

    public IReadOnlyList<RunningApp> Apps { get; }

    public RelayCommand BrowseCommand { get; }

    public RunningApp? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value) && value is not null) AppName = value.Name;
        }
    }

    public string AppName
    {
        get => _appName;
        set
        {
            Set(ref _appName, value);
            CanAccept = !string.IsNullOrWhiteSpace(value);
        }
    }

    public string Result => Profile.NormalizeAppName(AppName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? AppName : AppName.Trim() + ".exe");

    private void Browse()
    {
        var dialog = new OpenFileDialog { Title = "Choose an app", Filter = "Programs (*.exe)|*.exe" };
        if (dialog.ShowDialog() == true) AppName = Path.GetFileName(dialog.FileName);
    }
}
