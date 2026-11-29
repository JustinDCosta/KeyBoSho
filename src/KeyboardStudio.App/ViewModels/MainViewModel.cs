using System.Collections.ObjectModel;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.App.Services;
using KeyboardStudio.Core.Validation;

namespace KeyboardStudio.App.ViewModels;

public sealed record NavItem(string Title, string Glyph, PageViewModel Page)
{
    public override string ToString() => Title;
}

public sealed record ProfileOption(Guid Id, string Name, bool IsActive, bool IsAppSpecific)
{
    public string Display => Name;

    public override string ToString() => IsActive ? $"{Name} (active)" : Name;
}

public enum EngineHealth
{
    Ok,
    Paused,
    Warning,
    Stopped,
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppState _state;
    private NavItem? _selectedNav;
    private ProfileOption? _selectedProfile;
    private bool _refreshingProfiles;
    private IReadOnlyList<ValidationIssue> _issues = [];
    private bool _showLoadMessage;

    public MainViewModel(AppState state, DialogService dialogs)
    {
        _state = state;
        Dialogs = dialogs;
        Keyboard = new KeyboardPageViewModel();
        Remaps = new RemapsPageViewModel();
        Shortcuts = new ShortcutsPageViewModel();
        Profiles = new ProfilesPageViewModel();
        Settings = new SettingsPageViewModel();

        NavItems =
        [
            new NavItem("Keyboard", Display.Glyphs.Keyboard, Keyboard),
            new NavItem("Key remaps", Display.Glyphs.Remap, Remaps),
            new NavItem("Shortcuts", Display.Glyphs.Shortcut, Shortcuts),
            new NavItem("Profiles", Display.Glyphs.Profiles, Profiles),
        ];
        FooterItems = [new NavItem("Settings", Display.Glyphs.Settings, Settings)];
        _selectedNav = NavItems[0];

        MakeActiveCommand = new RelayCommand(() => _state.SetActiveProfile(_state.EditingProfile.Id), () => !IsEditingActive);
        StartEngineCommand = new RelayCommand(() => _ = StartEngineAsync(), () => !_state.IsEngineRunning && !_state.IsEngineStarting);
        DismissLoadMessageCommand = new RelayCommand(() => ShowLoadMessage = false);
        ShowIssuesCommand = new RelayCommand(() => _ = ShowIssuesAsync());
        _showLoadMessage = state.LoadMessage is not null;

        _state.Changed += RefreshAll;
        _state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppState.Engine) or nameof(AppState.IsEngineStarting)) RaiseEngine();
        };
        RefreshAll();
    }

    public DialogService Dialogs { get; }

    public KeyboardPageViewModel Keyboard { get; }
    public RemapsPageViewModel Remaps { get; }
    public ShortcutsPageViewModel Shortcuts { get; }
    public ProfilesPageViewModel Profiles { get; }
    public SettingsPageViewModel Settings { get; }

    public IReadOnlyList<NavItem> NavItems { get; }
    public IReadOnlyList<NavItem> FooterItems { get; }

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (value is null || !Set(ref _selectedNav, value)) return;
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(SelectedMainNav));
            OnPropertyChanged(nameof(SelectedFooterNav));
            value.Page.Refresh();
        }
    }

    public NavItem? SelectedMainNav
    {
        get => NavItems.Contains(_selectedNav!) ? _selectedNav : null;
        set { if (value is not null) SelectedNav = value; }
    }

    public NavItem? SelectedFooterNav
    {
        get => FooterItems.Contains(_selectedNav!) ? _selectedNav : null;
        set { if (value is not null) SelectedNav = value; }
    }

    public PageViewModel CurrentPage => _selectedNav!.Page;

    public void Navigate(PageViewModel page) => SelectedNav = NavItems.Concat(FooterItems).First(n => n.Page == page);

    // ---- Profile selector --------------------------------------------------------------------

    public ObservableCollection<ProfileOption> ProfileOptions { get; } = [];

    public ProfileOption? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value) || value is null || _refreshingProfiles) return;
            _state.SetEditingProfile(value.Id);
        }
    }

    public bool IsEditingActive => _state.EditingProfile.Id == _state.Settings.ActiveProfileId;

    public string? EditingAppsText => _state.EditingProfile.Applications.Count == 0
        ? null
        : "Applies automatically in " + string.Join(", ", _state.EditingProfile.Applications);

    public RelayCommand MakeActiveCommand { get; }

    // ---- Validation summary ------------------------------------------------------------------

    public int ErrorCount => _issues.Count(i => i.Severity == IssueSeverity.Error);

    public int WarningCount => _issues.Count(i => i.Severity == IssueSeverity.Warning);

    public bool HasIssues => _issues.Count > 0;

    public string IssueSummary
    {
        get
        {
            if (_issues.Count == 0) return "";
            var first = _issues.OrderByDescending(i => i.Severity).First().Message;
            var more = _issues.Count - 1;
            return more > 0 ? $"{first} (+{Display.Plural(more, "more issue")})" : first;
        }
    }

    public bool HasErrors => ErrorCount > 0;

    public RelayCommand ShowIssuesCommand { get; }

    private async Task ShowIssuesAsync()
    {
        if (_issues.Count == 0) return;
        var lines = _issues.OrderByDescending(i => i.Severity).Select(i => (i.Severity == IssueSeverity.Error ? "Error: " : "Warning: ") + i.Message);
        await Dialogs.AlertAsync($"Issues in “{_state.EditingProfile.Name}”", string.Join("\n\n", lines));
    }

    // ---- Load message ------------------------------------------------------------------------

    public string? LoadMessage => _state.LoadMessage;

    public bool ShowLoadMessage { get => _showLoadMessage; set => Set(ref _showLoadMessage, value); }

    public RelayCommand DismissLoadMessageCommand { get; }

    // ---- Engine status -----------------------------------------------------------------------

    public bool RemappingEnabled
    {
        get => _state.Settings.RemappingEnabled;
        set
        {
            if (value == _state.Settings.RemappingEnabled) return;
            _state.SetRemappingEnabled(value);
        }
    }

    public EngineHealth Health
    {
        get
        {
            var e = _state.Engine;
            if (e is null) return EngineHealth.Stopped;
            if (e.Paused || !_state.Settings.RemappingEnabled) return EngineHealth.Paused;
            if (e.ForegroundUnreachable || !e.HookInstalled) return EngineHealth.Warning;
            return EngineHealth.Ok;
        }
    }

    public string StatusTitle => _state.Engine switch
    {
        null when _state.IsEngineStarting => "Starting engine…",
        null => "Engine not running",
        { Paused: true } => "Remapping paused",
        { HookInstalled: false } => "Keyboard hook missing",
        _ => "Remapping on",
    };

    public string StatusDetail
    {
        get
        {
            var e = _state.Engine;
            if (e is null) return "Keys are not remapped.";
            if (e.Paused) return "All keys behave normally.";
            if (e.ForegroundUnreachable)
                return $"{e.ForegroundProcess ?? "The focused app"} runs as administrator; keys are not remapped there.";
            return e.MatchedApp is null ? e.EffectiveProfileName ?? "" : $"{e.EffectiveProfileName} · {e.MatchedApp}";
        }
    }

    public bool IsEngineRunning => _state.IsEngineRunning;

    public RelayCommand StartEngineCommand { get; }

    private async Task StartEngineAsync()
    {
        var error = await _state.EnsureEngineRunningAsync(allowElevationPrompt: _state.Settings.RunElevated);
        if (error is not null) await Dialogs.AlertAsync("The engine could not be started", error);
    }

    private void RaiseEngine()
    {
        OnPropertyChanged(nameof(Health));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(IsEngineRunning));
        OnPropertyChanged(nameof(RemappingEnabled));
    }

    private void RefreshAll()
    {
        _refreshingProfiles = true;
        try
        {
            ProfileOptions.Clear();
            foreach (var p in _state.Settings.Profiles)
                ProfileOptions.Add(new ProfileOption(p.Id, p.Name, p.Id == _state.Settings.ActiveProfileId, p.IsAppSpecific));
            _selectedProfile = ProfileOptions.FirstOrDefault(o => o.Id == _state.EditingProfile.Id);
            OnPropertyChanged(nameof(SelectedProfile));
        }
        finally
        {
            _refreshingProfiles = false;
        }

        _issues = _state.Validate(_state.EditingProfile);
        OnPropertyChanged(nameof(IsEditingActive));
        OnPropertyChanged(nameof(EditingAppsText));
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(IssueSummary));
        RaiseEngine();

        Keyboard.Refresh();
        CurrentPage.Refresh();
    }
}
