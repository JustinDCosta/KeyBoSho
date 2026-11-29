using System.Collections.ObjectModel;
using System.IO;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Storage;
using Microsoft.Win32;

namespace KeyboardStudio.App.ViewModels;

public sealed class ProfileRow : ObservableObject
{
    public ProfileRow(Profile profile, bool isActive, bool isEditing)
    {
        Profile = profile;
        IsActive = isActive;
        IsEditing = isEditing;
        var parts = new List<string>
        {
            Display.Plural(profile.KeyRemaps.Count, "remap"),
            Display.Plural(profile.Shortcuts.Count, "shortcut"),
        };
        Summary = string.Join(" · ", parts);
        AppsText = profile.Applications.Count == 0 ? null : "Automatic for " + string.Join(", ", profile.Applications);
    }

    public Profile Profile { get; }
    public string Name => Profile.Name;
    public bool IsActive { get; }
    public bool IsEditing { get; }
    public string Summary { get; }
    public string? AppsText { get; }
    public bool HasApps => AppsText is not null;
}

public sealed class ProfilesPageViewModel : PageViewModel
{
    private string? _message;

    public ProfilesPageViewModel()
    {
        NewCommand = new RelayCommand(() => _ = NewAsync());
        ImportCommand = new RelayCommand(() => _ = ImportAsync());
        ExportAllCommand = new RelayCommand(() => Export(State.Settings.Profiles, "Keyboard Studio profiles"));
        SelectCommand = new RelayCommand(p => { if (p is ProfileRow r) State.SetEditingProfile(r.Profile.Id); });
        ActivateCommand = new RelayCommand(p => { if (p is ProfileRow r) State.SetActiveProfile(r.Profile.Id); });
        RenameCommand = new RelayCommand(p => { if (p is ProfileRow r) _ = RenameAsync(r.Profile); });
        DuplicateCommand = new RelayCommand(p => { if (p is ProfileRow r) Duplicate(r.Profile); });
        ExportCommand = new RelayCommand(p => { if (p is ProfileRow r) Export([r.Profile], r.Profile.Name); });
        DeleteCommand = new RelayCommand(p => { if (p is ProfileRow r) _ = DeleteAsync(r.Profile); }, p => State.Settings.Profiles.Count > 1);
        AddAppCommand = new RelayCommand(() => _ = AddAppAsync());
        RemoveAppCommand = new RelayCommand(p =>
        {
            if (p is not string app) return;
            Profile.Applications.Remove(app);
            State.Save();
        });
    }

    public override string Title => "Profiles";

    public override string Subtitle => "Keep separate sets of remaps and shortcuts, and switch between them or apply them per app.";

    public override bool ShowsProfileSelector => false;

    public ObservableCollection<ProfileRow> Items { get; } = [];

    public ObservableCollection<string> Apps { get; } = [];

    public string EditingName => Profile.Name;

    public bool EditingIsActive => Profile.Id == State.Settings.ActiveProfileId;

    public bool HasApps => Apps.Count > 0;

    public bool IncludeActiveProfile
    {
        get => Profile.IncludeActiveProfile;
        set
        {
            if (Profile.IncludeActiveProfile == value) return;
            Profile.IncludeActiveProfile = value;
            State.Save();
        }
    }

    public string? Message { get => _message; set => Set(ref _message, value); }

    public RelayCommand NewCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportAllCommand { get; }
    public RelayCommand SelectCommand { get; }
    public RelayCommand ActivateCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand AddAppCommand { get; }
    public RelayCommand RemoveAppCommand { get; }

    public override void Refresh()
    {
        var settings = State.Settings;
        var editing = Profile;
        Items.Clear();
        foreach (var p in settings.Profiles)
            Items.Add(new ProfileRow(p, p.Id == settings.ActiveProfileId, p.Id == editing.Id));

        Apps.Clear();
        foreach (var a in editing.Applications) Apps.Add(a);
        OnPropertyChanged(nameof(EditingName));
        OnPropertyChanged(nameof(EditingIsActive));
        OnPropertyChanged(nameof(HasApps));
        OnPropertyChanged(nameof(IncludeActiveProfile));
    }

    private async Task NewAsync()
    {
        var name = await Dialogs.PromptAsync("New profile", "Name", ProfileExchange.UniqueName("New profile", State.Settings.Profiles.Select(p => p.Name)), "Create");
        if (name is null) return;
        var profile = new Profile { Name = ProfileExchange.UniqueName(name, State.Settings.Profiles.Select(p => p.Name)) };
        State.Settings.Profiles.Add(profile);
        State.Save();
        State.SetEditingProfile(profile.Id);
    }

    private async Task RenameAsync(Profile profile)
    {
        var name = await Dialogs.PromptAsync("Rename profile", "Name", profile.Name);
        if (name is null || name == profile.Name) return;
        profile.Name = ProfileExchange.UniqueName(name, State.Settings.Profiles.Where(p => p != profile).Select(p => p.Name));
        State.Save();
    }

    private void Duplicate(Profile profile)
    {
        var copy = ProfileExchange.Duplicate(profile, State.Settings.Profiles.Select(p => p.Name));
        var index = State.Settings.Profiles.IndexOf(profile);
        State.Settings.Profiles.Insert(index + 1, copy);
        State.Save();
        State.SetEditingProfile(copy.Id);
    }

    private async Task DeleteAsync(Profile profile)
    {
        if (State.Settings.Profiles.Count <= 1) return;
        var ok = await Dialogs.ConfirmAsync($"Delete “{profile.Name}”?",
            $"Its {Display.Plural(profile.KeyRemaps.Count, "remap")} and {Display.Plural(profile.Shortcuts.Count, "shortcut")} will be removed. Export it first if you may want it back.",
            "Delete", destructive: true);
        if (!ok) return;
        State.Settings.Profiles.Remove(profile);
        foreach (var s in State.Settings.Profiles.SelectMany(p => p.Shortcuts))
            if (s.Action.Kind == ActionKind.SwitchProfile && s.Action.ProfileId == profile.Id) s.Action.ProfileId = null;
        State.Save();
        State.SetEditingProfile(State.Settings.ActiveProfileId);
    }

    private void Export(IEnumerable<Profile> profiles, string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export profiles",
            FileName = MakeFileName(suggestedName) + ProfileExchange.FileExtension,
            Filter = $"Keyboard Studio profiles (*{ProfileExchange.FileExtension})|*{ProfileExchange.FileExtension}|JSON files (*.json)|*.json",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, ProfileExchange.Export(profiles));
            Message = $"Exported to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = Dialogs.AlertAsync("Export failed", ex.Message);
        }
    }

    private static string MakeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import profiles",
            Filter = $"Keyboard Studio profiles (*{ProfileExchange.FileExtension};*.json)|*{ProfileExchange.FileExtension};*.json|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var json = await File.ReadAllTextAsync(dialog.FileName);
            var result = ProfileExchange.Import(json, State.Settings);
            State.Save();
            if (result.Imported.Count > 0) State.SetEditingProfile(result.Imported[0].Id);
            var summary = $"Imported {Display.Plural(result.Imported.Count, "profile")}: {string.Join(", ", result.Imported.Select(p => p.Name))}.";
            Message = summary;
            if (result.Notes.Count > 0) await Dialogs.AlertAsync("Profiles imported", summary + "\n\n" + string.Join("\n", result.Notes));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.AlertAsync("Import failed", ex.Message);
        }
    }

    private async Task AddAppAsync()
    {
        var picker = new AppPickerViewModel();
        if (!await Dialogs.ShowAsync(picker)) return;
        var app = picker.Result;
        var owner = State.Settings.Profiles.FirstOrDefault(p => p != Profile && p.Applications.Contains(app));
        if (owner is not null)
        {
            var move = await Dialogs.ConfirmAsync($"{app} is used by “{owner.Name}”",
                "An app can only activate one profile. Move it to this profile?", "Move here");
            if (!move) return;
            owner.Applications.Remove(app);
        }

        if (!Profile.Applications.Contains(app)) Profile.Applications.Add(app);
        State.Save();
    }
}
