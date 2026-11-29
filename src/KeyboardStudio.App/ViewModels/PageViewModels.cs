using System.Collections.ObjectModel;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.App.Services;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Validation;

namespace KeyboardStudio.App.ViewModels;

public static class AppServices
{
    public static AppState State { get; set; } = null!;
    public static DialogService Dialogs { get; set; } = null!;
    public static KeyCaptureService Capture { get; set; } = null!;
}

public abstract class PageViewModel : ObservableObject
{
    protected AppState State => AppServices.State;
    protected DialogService Dialogs => AppServices.Dialogs;
    protected Profile Profile => State.EditingProfile;

    public abstract string Title { get; }

    public virtual string? Subtitle => null;

    /// <summary>Whether the header shows the profile selector.</summary>
    public virtual bool ShowsProfileSelector => true;

    public abstract void Refresh();

    // Shared editor entry points used by several pages.
    public async Task EditRemapAsync(KeyRemap? existing, ushort? presetFrom = null)
    {
        var profile = Profile;
        var editor = new RemapEditorViewModel(profile, existing, presetFrom);
        State.ReloadSuspensions++;
        try
        {
            if (!await Dialogs.ShowAsync(editor)) return;
        }
        finally
        {
            State.ReloadSuspensions--;
        }

        var remap = editor.Build();
        var index = existing is null ? -1 : profile.KeyRemaps.IndexOf(existing);
        if (index >= 0) profile.KeyRemaps[index] = remap;
        else profile.KeyRemaps.Add(remap);
        State.Save();
    }

    public async Task EditShortcutAsync(ShortcutRule? existing, KeyChord? presetTrigger = null)
    {
        var profile = Profile;
        var editor = new ShortcutEditorViewModel(State.Settings, profile, existing, presetTrigger);
        State.ReloadSuspensions++;
        try
        {
            if (!await Dialogs.ShowAsync(editor)) return;
        }
        finally
        {
            State.ReloadSuspensions--;
        }

        var rule = editor.Build();
        var index = existing is null ? -1 : profile.Shortcuts.IndexOf(existing);
        if (index >= 0) profile.Shortcuts[index] = rule;
        else profile.Shortcuts.Add(rule);
        State.Save();
    }
}

/// <summary>A row in the remap list.</summary>
public sealed class RemapRow : ObservableObject
{
    private readonly Action<RemapRow, bool> _toggled;
    private bool _enabled;

    public RemapRow(KeyRemap remap, ValidationIssue? issue, Action<RemapRow, bool> toggled)
    {
        Remap = remap;
        _enabled = remap.Enabled;
        _toggled = toggled;
        From = [Display.KeyLabel(remap.From)];
        FromName = Display.KeyName(remap.From);
        To = Display.Keycaps(remap.To);
        Issue = issue?.Message;
        IsError = issue?.Severity == IssueSeverity.Error;
    }

    public KeyRemap Remap { get; }
    public IReadOnlyList<string> From { get; }
    public string FromName { get; }
    public IReadOnlyList<string> To { get; }
    public bool IsDisabledKey => Remap.To is null;
    public string? Issue { get; }
    public bool IsError { get; }

    public string Description => Remap.To is null
        ? $"{FromName} does nothing"
        : Remap.To.HasModifiers
            ? $"{FromName} sends {Display.ChordName(Remap.To)}"
            : $"{FromName} acts as {Display.KeyName(Remap.To.Key)}";

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) _toggled(this, value);
        }
    }
}

public sealed class RemapsPageViewModel : PageViewModel
{
    public RemapsPageViewModel()
    {
        AddCommand = new RelayCommand(() => _ = EditRemapAsync(null));
        EditCommand = new RelayCommand(p => { if (p is RemapRow r) _ = EditRemapAsync(r.Remap); });
        DeleteCommand = new RelayCommand(p =>
        {
            if (p is not RemapRow r) return;
            Profile.KeyRemaps.Remove(r.Remap);
            State.Save();
        });
    }

    public override string Title => "Key remaps";

    public override string Subtitle => "Change what a key does everywhere, including inside key combinations.";

    public ObservableCollection<RemapRow> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public RelayCommand AddCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public override void Refresh()
    {
        var issues = State.Validate(Profile);
        Items.Clear();
        foreach (var r in Profile.KeyRemaps)
        {
            var issue = issues.Where(i => i.ItemId == r.Id).OrderByDescending(i => i.Severity).FirstOrDefault();
            Items.Add(new RemapRow(r, issue, (row, enabled) =>
            {
                row.Remap.Enabled = enabled;
                State.Save();
            }));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}

/// <summary>A row in the shortcut list.</summary>
public sealed class ShortcutRow : ObservableObject
{
    private readonly Action<ShortcutRow, bool> _toggled;
    private bool _enabled;

    public ShortcutRow(ShortcutRule rule, SettingsDocument settings, ValidationIssue? issue, Action<ShortcutRow, bool> toggled)
    {
        Rule = rule;
        _enabled = rule.Enabled;
        _toggled = toggled;
        Trigger = Display.Keycaps(rule.Trigger);
        (ActionGlyph, ActionText) = Display.DescribeAction(rule.Action, settings);
        Issue = issue?.Message;
        IsError = issue?.Severity == IssueSeverity.Error;
    }

    public ShortcutRule Rule { get; }
    public IReadOnlyList<string> Trigger { get; }
    public string ActionGlyph { get; }
    public string ActionText { get; }
    public string? Name => Rule.Name;
    public bool HasName => !string.IsNullOrWhiteSpace(Rule.Name);
    public string? Issue { get; }
    public bool IsError { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) _toggled(this, value);
        }
    }
}

public sealed class ShortcutsPageViewModel : PageViewModel
{
    public ShortcutsPageViewModel()
    {
        AddCommand = new RelayCommand(() => _ = EditShortcutAsync(null));
        EditCommand = new RelayCommand(p => { if (p is ShortcutRow r) _ = EditShortcutAsync(r.Rule); });
        DeleteCommand = new RelayCommand(p =>
        {
            if (p is not ShortcutRow r) return;
            Profile.Shortcuts.Remove(r.Rule);
            State.Save();
        });
    }

    public override string Title => "Shortcuts";

    public override string Subtitle => "Run key combinations, text, macros and apps from a shortcut.";

    public ObservableCollection<ShortcutRow> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public RelayCommand AddCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public override void Refresh()
    {
        var issues = State.Validate(Profile);
        Items.Clear();
        foreach (var s in Profile.Shortcuts)
        {
            var issue = issues.Where(i => i.ItemId == s.Id).OrderByDescending(i => i.Severity).FirstOrDefault();
            Items.Add(new ShortcutRow(s, State.Settings, issue, (row, enabled) =>
            {
                row.Rule.Enabled = enabled;
                State.Save();
            }));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}
