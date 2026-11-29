using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Platform.OS;
using Microsoft.Win32;

namespace KeyboardStudio.App.ViewModels;

public sealed class SettingsPageViewModel : PageViewModel
{
    private string? _startupMessage;
    private string? _backupMessage;
    private bool _busy;

    public SettingsPageViewModel()
    {
        RestartEngineCommand = new RelayCommand(() => _ = RestartAsync(), () => !_busy);
        StopEngineCommand = new RelayCommand(() => _ = StopAsync(), () => !_busy && State.IsEngineRunning);
        StartEngineCommand = new RelayCommand(() => _ = StartAsync(), () => !_busy && !State.IsEngineRunning);
        OpenSettingsFolderCommand = new RelayCommand(() => OpenFolder(State.Store.Directory));
        OpenLogFolderCommand = new RelayCommand(() => OpenFolder(AppPaths.LogDirectory));
        CreateBackupCommand = new RelayCommand(CreateBackup);
        RestoreBackupCommand = new RelayCommand(() => _ = RestoreAsync());
        ResetAllCommand = new RelayCommand(() => _ = ResetAsync());
        State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(State.Engine) or nameof(State.IsEngineStarting)) RaiseEngine();
        };
    }

    public override string Title => "Settings";

    public override bool ShowsProfileSelector => false;

    public RelayCommand RestartEngineCommand { get; }
    public RelayCommand StopEngineCommand { get; }
    public RelayCommand StartEngineCommand { get; }
    public RelayCommand OpenSettingsFolderCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand CreateBackupCommand { get; }
    public RelayCommand RestoreBackupCommand { get; }
    public RelayCommand ResetAllCommand { get; }

    public string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public string SettingsFolder => State.Store.Directory;

    public bool IsEngineRunning => State.IsEngineRunning;

    public string EngineTitle => State.Engine switch
    {
        null when State.IsEngineStarting => "Starting…",
        null => "Not running",
        { Paused: true } => "Running · remapping paused",
        _ => "Running",
    };

    public string EngineDetail
    {
        get
        {
            var e = State.Engine;
            if (e is null) return "Mappings are not applied while the engine is stopped.";
            var parts = new List<string>
            {
                $"Process {e.ProcessId}",
                e.IsElevated ? "running as administrator" : "running with standard rights",
                $"started {e.StartedAt.LocalDateTime:t}",
            };
            if (e.HookReinstalls > 0) parts.Add($"hook re-installed {e.HookReinstalls}×");
            return string.Join(" · ", parts);
        }
    }

    public string? EngineError => State.Engine?.LastError ?? State.Engine?.StartupMessage;

    public bool RemappingEnabled
    {
        get => State.Settings.RemappingEnabled;
        set
        {
            if (value == State.Settings.RemappingEnabled) return;
            State.SetRemappingEnabled(value);
        }
    }

    public bool StartWithWindows
    {
        get => State.Settings.StartWithWindows;
        set
        {
            if (value == State.Settings.StartWithWindows) return;
            State.Settings.StartWithWindows = value;
            State.Save();
            ApplyStartup();
        }
    }

    public bool RunElevated
    {
        get => State.Settings.RunElevated;
        set
        {
            if (value == State.Settings.RunElevated) return;
            _ = SetRunElevatedAsync(value);
        }
    }

    public ThemePreference Theme
    {
        get => State.Settings.Theme;
        set
        {
            if (value == State.Settings.Theme) return;
            State.Settings.Theme = value;
            State.Save();
            ((App)Application.Current).ApplyTheme(value);
        }
    }

    public IReadOnlyList<ThemePreference> Themes { get; } = Enum.GetValues<ThemePreference>();

    public string? StartupMessage { get => _startupMessage; private set => Set(ref _startupMessage, value); }

    public string? BackupMessage { get => _backupMessage; private set => Set(ref _backupMessage, value); }

    public override void Refresh()
    {
        OnPropertyChanged(nameof(RemappingEnabled));
        OnPropertyChanged(nameof(StartWithWindows));
        OnPropertyChanged(nameof(RunElevated));
        OnPropertyChanged(nameof(Theme));
        RaiseEngine();
    }

    private void RaiseEngine()
    {
        OnPropertyChanged(nameof(IsEngineRunning));
        OnPropertyChanged(nameof(EngineTitle));
        OnPropertyChanged(nameof(EngineDetail));
        OnPropertyChanged(nameof(EngineError));
    }

    private void ApplyStartup()
    {
        // Registration needs the path of the engine next to this app.
        StartupMessage = StartupManager.Apply(State.Settings.StartWithWindows, State.Settings.RunElevated, AppPaths.EngineExecutable);
        if (StartupMessage is null && State.Settings.RunElevated && State.Settings.StartWithWindows && !StartupManager.ElevatedTaskExists())
            StartupMessage = "Elevated startup will be registered the next time the engine runs as administrator.";
    }

    private async Task SetRunElevatedAsync(bool elevated)
    {
        if (elevated)
        {
            var ok = await Dialogs.ConfirmAsync("Run the engine as administrator?",
                "Windows does not let a normal app see keys typed into apps that run as administrator (for example an elevated terminal). " +
                "Running the engine as administrator removes that gap. Windows will ask for permission now" +
                (State.Settings.StartWithWindows ? ", and Keyboard Studio will register a startup task so you are not asked at every sign-in." : "."),
                "Continue");
            if (!ok)
            {
                OnPropertyChanged(nameof(RunElevated));
                return;
            }
        }

        State.Settings.RunElevated = elevated;
        State.Save();
        _busy = true;
        try
        {
            var error = await State.RestartEngineAsync(allowElevationPrompt: true);
            if (error is not null && elevated)
            {
                State.Settings.RunElevated = false;
                State.Save();
                await State.EnsureEngineRunningAsync(false);
                await Dialogs.AlertAsync("The engine is still running with standard rights", error);
            }
            else if (error is not null)
            {
                await Dialogs.AlertAsync("The engine could not be restarted", error);
            }

            if (!elevated) ApplyStartup();
        }
        finally
        {
            _busy = false;
            OnPropertyChanged(nameof(RunElevated));
        }
    }

    private async Task RestartAsync()
    {
        _busy = true;
        try
        {
            var error = await State.RestartEngineAsync(allowElevationPrompt: State.Settings.RunElevated);
            if (error is not null) await Dialogs.AlertAsync("The engine could not be restarted", error);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StopAsync()
    {
        var ok = await Dialogs.ConfirmAsync("Stop the engine?", "All keys will behave normally until the engine is started again (or until you next sign in, if it starts with Windows).", "Stop engine");
        if (!ok) return;
        _busy = true;
        try
        {
            await State.StopEngineAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartAsync()
    {
        _busy = true;
        try
        {
            var error = await State.EnsureEngineRunningAsync(allowElevationPrompt: State.Settings.RunElevated);
            if (error is not null) await Dialogs.AlertAsync("The engine could not be started", error);
        }
        finally
        {
            _busy = false;
        }
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
    }

    private void CreateBackup()
    {
        try
        {
            var path = State.Store.CreateSnapshot("manual");
            BackupMessage = $"Backup saved as {Path.GetFileName(path)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupMessage = $"Backup failed: {ex.Message}";
        }
    }

    private async Task RestoreAsync()
    {
        Directory.CreateDirectory(State.Store.SnapshotDirectory);
        var dialog = new OpenFileDialog
        {
            Title = "Restore settings from a backup",
            InitialDirectory = State.Store.SnapshotDirectory,
            Filter = "Settings backups (*.json)|*.json",
        };
        if (dialog.ShowDialog() != true) return;
        var ok = await Dialogs.ConfirmAsync("Replace all settings?", $"All profiles will be replaced with the contents of {Path.GetFileName(dialog.FileName)}. A backup of the current settings is made first.", "Restore", destructive: true);
        if (!ok) return;
        try
        {
            State.Store.CreateSnapshot("before-restore");
            State.Store.RestoreFrom(dialog.FileName);
            State.ReloadAfterRestore();
            BackupMessage = $"Settings restored from {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.AlertAsync("Restore failed", ex.Message);
        }
    }

    private async Task ResetAsync()
    {
        var ok = await Dialogs.ConfirmAsync("Reset all settings?",
            "Every profile, remap and shortcut will be removed and all keys will behave normally. A backup of the current settings is saved first, so you can restore it later.",
            "Reset everything", destructive: true);
        if (!ok) return;
        string snapshot;
        try
        {
            snapshot = State.Store.CreateSnapshot("before-reset");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.AlertAsync("Reset cancelled", $"The current settings could not be backed up: {ex.Message}");
            return;
        }

        var fresh = SettingsDocument.CreateDefault();
        fresh.Theme = State.Settings.Theme;
        fresh.StartWithWindows = State.Settings.StartWithWindows;
        fresh.RunElevated = State.Settings.RunElevated;
        State.ReplaceAll(fresh);
        BackupMessage = $"Settings reset. Previous settings saved as {Path.GetFileName(snapshot)}.";
    }
}
