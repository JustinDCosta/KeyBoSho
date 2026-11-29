using System.Collections.ObjectModel;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Validation;

namespace KeyboardStudio.App.ViewModels;

public sealed record KeyShortcutRow(ShortcutRule Rule, IReadOnlyList<string> Trigger, string ActionGlyph, string ActionText);

/// <summary>The interactive keyboard editor.</summary>
public sealed class KeyboardPageViewModel : PageViewModel
{
    private readonly Dictionary<ushort, KeyItem> _byCode;
    private KeyItem? _selected;
    private string _selectedStatus = "";
    private string? _selectedWarning;
    private KeyRemap? _selectedRemap;
    private int _remapCount;
    private int _disabledCount;
    private int _shortcutKeyCount;

    public KeyboardPageViewModel()
    {
        Keys = new ObservableCollection<KeyItem>(KeyboardLayout.Create());
        _byCode = Keys.ToDictionary(k => k.Code);
        SelectCommand = new RelayCommand(p => Selected = p as KeyItem);
        RemapCommand = new RelayCommand(() => { if (_selected is not null) _ = EditRemapAsync(_selectedRemap, _selected.Code); }, () => _selected is not null);
        DisableCommand = new RelayCommand(() => _ = ToggleDisabledAsync(), () => _selected is not null);
        ResetCommand = new RelayCommand(Reset, () => _selectedRemap is not null);
        AddShortcutCommand = new RelayCommand(() =>
        {
            if (_selected is not null && !Modifiers.IsModifier(_selected.Code)) _ = EditShortcutAsync(null, new KeyChord(_selected.Code, KeyCodes.Ctrl));
            else _ = EditShortcutAsync(null);
        });
        EditShortcutCommand = new RelayCommand(p => { if (p is KeyShortcutRow row) _ = EditShortcutAsync(row.Rule); });
    }

    public override string Title => "Keyboard";

    public override string? Subtitle => "Click a key, or press it on your keyboard, to see and change what it does.";

    public ObservableCollection<KeyItem> Keys { get; }

    public double CanvasWidth => KeyboardLayout.PixelWidth;

    public double CanvasHeight => KeyboardLayout.PixelHeight;

    public ObservableCollection<KeyShortcutRow> SelectedShortcuts { get; } = [];

    public RelayCommand SelectCommand { get; }
    public RelayCommand RemapCommand { get; }
    public RelayCommand DisableCommand { get; }
    public RelayCommand ResetCommand { get; }
    public RelayCommand AddShortcutCommand { get; }
    public RelayCommand EditShortcutCommand { get; }

    public KeyItem? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            if (_selected is not null) _selected.IsSelected = false;
            _selected = value;
            if (_selected is not null) _selected.IsSelected = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            UpdateSelectionDetails();
        }
    }

    public bool HasSelection => _selected is not null;

    public string SelectedName => _selected is null ? "" : Display.KeyName(_selected.Code);

    public string SelectedLegend => _selected is null ? "" : KeyboardLayout.Legend(_selected.Code) is { Length: > 0 } l ? l : "Space";

    public string SelectedCategory => _selected is null ? "" : $"{KeyCatalog.CategoryName(KeyCatalog.Get(_selected.Code).Category)} · VK 0x{(_selected.Code & 0xFF):X2}";

    public string SelectedStatus { get => _selectedStatus; private set => Set(ref _selectedStatus, value); }

    public string? SelectedWarning { get => _selectedWarning; private set => Set(ref _selectedWarning, value); }

    public bool IsSelectedRemapped => _selectedRemap is not null;

    public bool IsSelectedDisabled => _selectedRemap is { To: null };

    public string DisableText => IsSelectedDisabled ? "Enable key" : "Disable key";

    public string RemapText => _selectedRemap is null ? "Remap…" : "Change…";

    public bool HasSelectedShortcuts => SelectedShortcuts.Count > 0;

    public int RemapCount { get => _remapCount; private set => Set(ref _remapCount, value); }
    public int DisabledCount { get => _disabledCount; private set => Set(ref _disabledCount, value); }
    public int ShortcutKeyCount { get => _shortcutKeyCount; private set => Set(ref _shortcutKeyCount, value); }

    public override void Refresh()
    {
        var profile = Profile;
        var issues = State.Validate(profile);
        var remaps = profile.KeyRemaps.Where(r => r.Enabled).GroupBy(r => r.From).ToDictionary(g => g.Key, g => g.First());
        var triggerKeys = profile.Shortcuts.Where(s => s.Enabled).Select(s => s.Trigger.Key).ToHashSet();

        foreach (var key in Keys)
        {
            key.Label = KeyboardLayout.Legend(key.Code);
            key.HasShortcut = triggerKeys.Contains(key.Code);
            if (remaps.TryGetValue(key.Code, out var remap))
            {
                key.State = remap.To is null ? KeyVisualState.Disabled : KeyVisualState.Remapped;
                key.Mapping = remap.To is null ? "Off" : string.Join("+", Display.Keycaps(remap.To).Select(Shorten));
                key.HasWarning = issues.Any(i => i.ItemId == remap.Id);
            }
            else
            {
                key.State = KeyVisualState.Normal;
                key.Mapping = null;
                key.HasWarning = false;
            }

            key.ToolTip = BuildToolTip(key, remap);
        }

        RemapCount = remaps.Values.Count(r => r.To is not null);
        DisabledCount = remaps.Values.Count(r => r.To is null);
        ShortcutKeyCount = profile.Shortcuts.Count(s => s.Enabled);
        UpdateSelectionDetails();
    }

    private static string Shorten(string label) => label switch
    {
        "Left Ctrl" or "Right Ctrl" => "Ctrl",
        "Left Shift" or "Right Shift" => "Shift",
        "Left Alt" or "Right Alt" => "Alt",
        "Left Windows" or "Right Windows" => "Win",
        "Backspace" => "Bksp",
        "Caps Lock" => "Caps",
        _ => label,
    };

    private static string BuildToolTip(KeyItem key, KeyRemap? remap)
    {
        var name = Display.KeyName(key.Code);
        if (remap is null) return name;
        return remap.To is null ? $"{name}: disabled" : $"{name} → {Display.ChordText(remap.To)}";
    }

    /// <summary>Highlights a physically pressed key and selects it.</summary>
    public void OnPhysicalKey(ushort code, bool down, bool select)
    {
        if (!_byCode.TryGetValue(code, out var key)) return;
        key.IsPressed = down;
        if (down && select) Selected = key;
    }

    public void ClearPressed()
    {
        foreach (var k in Keys) k.IsPressed = false;
    }

    private void UpdateSelectionDetails()
    {
        SelectedShortcuts.Clear();
        _selectedRemap = null;
        SelectedWarning = null;
        if (_selected is not null)
        {
            var profile = Profile;
            var code = _selected.Code;
            _selectedRemap = profile.KeyRemaps.FirstOrDefault(r => r.Enabled && r.From == code);
            SelectedStatus = _selectedRemap switch
            {
                null => "Not remapped. The key works normally.",
                { To: null } => "Disabled. Pressing it does nothing.",
                { To.HasModifiers: true } r => $"Sends {Display.ChordName(r.To)}.",
                var r => $"Acts as {Display.KeyName(r.To!.Key)}.",
            };

            var issues = State.Validate(profile);
            if (_selectedRemap is not null)
                SelectedWarning = issues.FirstOrDefault(i => i.ItemId == _selectedRemap.Id)?.Message;

            foreach (var s in profile.Shortcuts.Where(s => s.Trigger.Key == code || s.Trigger.Modifiers.Any(m => Matches(m, code))))
            {
                var (glyph, text) = Display.DescribeAction(s.Action, State.Settings);
                SelectedShortcuts.Add(new KeyShortcutRow(s, Display.Keycaps(s.Trigger), glyph, text));
                if (SelectedShortcuts.Count >= 8) break;
            }
        }

        OnPropertyChanged(nameof(SelectedName));
        OnPropertyChanged(nameof(SelectedLegend));
        OnPropertyChanged(nameof(SelectedCategory));
        OnPropertyChanged(nameof(IsSelectedRemapped));
        OnPropertyChanged(nameof(IsSelectedDisabled));
        OnPropertyChanged(nameof(DisableText));
        OnPropertyChanged(nameof(RemapText));
        OnPropertyChanged(nameof(HasSelectedShortcuts));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private static bool Matches(ushort modifier, ushort key) =>
        modifier == key || (Modifiers.IsGenericModifier(modifier) && Modifiers.Family(modifier) == Modifiers.Family(key));

    private async Task ToggleDisabledAsync()
    {
        if (_selected is null) return;
        var profile = Profile;
        var code = _selected.Code;
        var existing = profile.KeyRemaps.FirstOrDefault(r => r.From == code);
        if (existing is { To: null })
        {
            profile.KeyRemaps.Remove(existing);
            State.Save();
            return;
        }

        var simulated = profile.KeyRemaps.Where(r => r.Enabled && r != existing).ToList();
        simulated.Add(new KeyRemap { From = code, To = null });
        var warnings = ProfileValidator.EssentialKeyWarnings(simulated).ToList();
        if (warnings.Count > 0)
        {
            var ok = await Dialogs.ConfirmAsync($"Disable {Display.KeyName(code)}?", warnings[0].Message, "Disable key", destructive: true);
            if (!ok) return;
        }

        if (existing is not null) profile.KeyRemaps.Remove(existing);
        profile.KeyRemaps.Add(new KeyRemap { From = code, To = null });
        State.Save();
    }

    private void Reset()
    {
        if (_selected is null) return;
        Profile.KeyRemaps.RemoveAll(r => r.From == _selected.Code);
        State.Save();
    }
}
