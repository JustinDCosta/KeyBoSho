using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Core.Validation;
using KeyboardStudio.Platform.Ipc;
using KeyboardStudio.Platform.OS;

namespace KeyboardStudio.App.Services;

/// <summary>
/// The app's single source of truth: the settings document being edited, persistence, change
/// notification, and the connection to the background engine.
/// </summary>
public sealed class AppState : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _reloadDebounce;
    private DateTime _knownWriteTime;
    private Guid _editingProfileId;
    private EngineStatus? _engine;
    private bool _engineStarting;
    private bool _statusBusy;

    public AppState(SettingsStore store, bool connectToEngine)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        Store = store;
        PipeName = EngineIpc.PipeName(store.Directory);
        ConnectToEngine = connectToEngine;

        var load = store.Load();
        Settings = load.Document;
        LoadMessage = load.Message;
        if (load.Status is LoadStatus.CreatedDefault or LoadStatus.RecoveredFromBackup or LoadStatus.ResetAfterCorruption)
            store.Save(Settings); // materialize defaults / repair the file
        _knownWriteTime = store.LastWriteTimeUtc;
        _editingProfileId = Settings.ActiveProfileId;

        _reloadDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => ReloadFromDiskIfChanged(), _dispatcher) { IsEnabled = false };
        try
        {
            _watcher = new FileSystemWatcher(store.Directory, SettingsStore.FileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += (_, _) => _dispatcher.BeginInvoke(RestartDebounce);
            _watcher.Created += (_, _) => _dispatcher.BeginInvoke(RestartDebounce);
            _watcher.Renamed += (_, _) => _dispatcher.BeginInvoke(RestartDebounce);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            _watcher = null;
        }

        _statusTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, async (_, _) => await RefreshEngineStatusAsync(), _dispatcher) { IsEnabled = connectToEngine };
    }

    public SettingsStore Store { get; }

    public string PipeName { get; }

    public bool ConnectToEngine { get; }

    /// <summary>Arguments for starting the engine; a non-default settings folder is passed along.</summary>
    public string EngineArguments =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Store.Directory)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(SettingsStore.DefaultDirectory)), StringComparison.OrdinalIgnoreCase)
            ? ""
            : $"--settings \"{Store.Directory}\"";

    public SettingsDocument Settings { get; private set; }

    /// <summary>Message about settings recovery shown once at startup.</summary>
    public string? LoadMessage { get; set; }

    /// <summary>Raised after the settings changed (saved locally or reloaded from disk).</summary>
    public event Action? Changed;

    public Profile EditingProfile => Settings.FindProfile(_editingProfileId) ?? Settings.ActiveProfile;

    public void SetEditingProfile(Guid id)
    {
        if (_editingProfileId == id || Settings.FindProfile(id) is null) return;
        _editingProfileId = id;
        OnPropertyChanged(nameof(EditingProfile));
        Changed?.Invoke();
    }

    public IReadOnlyList<ValidationIssue> Validate(Profile profile) => ProfileValidator.Validate(Settings, profile);

    /// <summary>
    /// Persists the edited content. Fields the engine also writes (active profile, remapping
    /// enabled) are taken from disk so a tray action is never overwritten by a stale copy.
    /// </summary>
    public void Save()
    {
        var content = Settings;
        var saved = Store.Update(disk =>
        {
            disk.Profiles = content.Profiles;
            disk.StartWithWindows = content.StartWithWindows;
            disk.RunElevated = content.RunElevated;
            disk.Theme = content.Theme;
        });
        Settings.ActiveProfileId = saved.ActiveProfileId;
        Settings.RemappingEnabled = saved.RemappingEnabled;
        _knownWriteTime = Store.LastWriteTimeUtc;
        NotifyChanged();
        _ = PingEngineAsync(EngineCommands.Reload);
    }

    public void SetActiveProfile(Guid id)
    {
        var saved = Store.Update(d =>
        {
            if (d.FindProfile(id) is not null) d.ActiveProfileId = id;
        });
        Settings.ActiveProfileId = saved.ActiveProfileId;
        _knownWriteTime = Store.LastWriteTimeUtc;
        NotifyChanged();
        _ = PingEngineAsync(EngineCommands.Reload);
    }

    public void SetRemappingEnabled(bool enabled)
    {
        var saved = Store.Update(d => d.RemappingEnabled = enabled);
        Settings.RemappingEnabled = saved.RemappingEnabled;
        _knownWriteTime = Store.LastWriteTimeUtc;
        NotifyChanged();
        _ = PingEngineAsync(EngineCommands.Reload);
    }

    /// <summary>Replaces all settings (reset or restore) and reloads.</summary>
    public void ReplaceAll(SettingsDocument doc)
    {
        Store.Save(doc);
        Settings = Store.Load().Document;
        _knownWriteTime = Store.LastWriteTimeUtc;
        _editingProfileId = Settings.ActiveProfileId;
        NotifyChanged();
        _ = PingEngineAsync(EngineCommands.Reload);
    }

    public void ReloadAfterRestore()
    {
        Settings = Store.Load().Document;
        _knownWriteTime = Store.LastWriteTimeUtc;
        _editingProfileId = Settings.ActiveProfileId;
        NotifyChanged();
        _ = PingEngineAsync(EngineCommands.Reload);
    }

    private void NotifyChanged()
    {
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(EditingProfile));
        Changed?.Invoke();
    }

    private void RestartDebounce()
    {
        _reloadDebounce.Stop();
        _reloadDebounce.Start();
    }

    /// <summary>Holds external reloads while a dialog is editing a copy of the data.</summary>
    public int ReloadSuspensions { get; set; }

    private void ReloadFromDiskIfChanged()
    {
        _reloadDebounce.Stop();
        if (Store.LastWriteTimeUtc == _knownWriteTime) return;
        if (ReloadSuspensions > 0)
        {
            RestartDebounce();
            return;
        }

        var load = Store.Load();
        _knownWriteTime = Store.LastWriteTimeUtc;
        var disk = load.Document;
        var sameContent = JsonSerializer.Serialize(disk.Profiles, SettingsSerializer.Options) ==
                          JsonSerializer.Serialize(Settings.Profiles, SettingsSerializer.Options);
        if (sameContent)
        {
            // Typical case: the engine changed the active profile or paused remapping.
            Settings.ActiveProfileId = disk.ActiveProfileId;
            Settings.RemappingEnabled = disk.RemappingEnabled;
            Settings.StartWithWindows = disk.StartWithWindows;
            Settings.RunElevated = disk.RunElevated;
            Settings.Theme = disk.Theme;
        }
        else
        {
            Settings = disk;
        }

        NotifyChanged();
    }

    // ---- Engine ------------------------------------------------------------------------------

    public EngineStatus? Engine
    {
        get => _engine;
        private set
        {
            var wasRunning = _engine is not null;
            _engine = value;
            if (wasRunning != (value is not null)) System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEngineRunning));
        }
    }

    public bool IsEngineRunning => _engine is not null;

    public bool IsEngineStarting
    {
        get => _engineStarting;
        private set => Set(ref _engineStarting, value);
    }

    public async Task RefreshEngineStatusAsync()
    {
        if (!ConnectToEngine || _statusBusy) return;
        _statusBusy = true;
        try
        {
            Engine = await EngineClient.GetStatusAsync(PipeName, 1200);
        }
        finally
        {
            _statusBusy = false;
        }
    }

    private async Task PingEngineAsync(string command)
    {
        if (!ConnectToEngine) return;
        await EngineClient.SendAsync(PipeName, command);
        await RefreshEngineStatusAsync();
    }

    /// <summary>Starts the engine if it is not running. Returns an error message on failure.</summary>
    public async Task<string?> EnsureEngineRunningAsync(bool allowElevationPrompt)
    {
        if (!ConnectToEngine) return null;
        if (EngineIpc.IsEngineRunning(Store.Directory))
        {
            await RefreshEngineStatusAsync();
            return null;
        }

        var exe = AppPaths.EngineExecutable;
        if (!File.Exists(exe)) return $"The engine was not found at {exe}.";

        IsEngineStarting = true;
        try
        {
            string? error = null;
            if (Settings.RunElevated)
            {
                if (StartupManager.ElevatedTaskExists() && TryRunElevatedTask())
                {
                }
                else if (allowElevationPrompt)
                {
                    if (!Elevation.TryStartElevated(exe, EngineArguments, out error)) return error;
                }
                else
                {
                    Process.Start(new ProcessStartInfo(exe, EngineArguments) { UseShellExecute = false, WorkingDirectory = AppPaths.BaseDirectory })?.Dispose();
                }
            }
            else
            {
                Process.Start(new ProcessStartInfo(exe, EngineArguments) { UseShellExecute = false, WorkingDirectory = AppPaths.BaseDirectory })?.Dispose();
            }

            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(150);
                await RefreshEngineStatusAsync();
                if (Engine is not null) return null;
            }

            return error ?? "The engine did not respond after starting.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
        finally
        {
            IsEngineStarting = false;
        }
    }

    private static bool TryRunElevatedTask()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{StartupManager.TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    public async Task StopEngineAsync()
    {
        if (!ConnectToEngine) return;
        await EngineClient.SendAsync(PipeName, EngineCommands.Shutdown);
        for (var i = 0; i < 30 && EngineIpc.IsEngineRunning(Store.Directory); i++) await Task.Delay(100);
        await RefreshEngineStatusAsync();
    }

    public async Task<string?> RestartEngineAsync(bool allowElevationPrompt)
    {
        await StopEngineAsync();
        return await EnsureEngineRunningAsync(allowElevationPrompt);
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _statusTimer.Stop();
        _reloadDebounce.Stop();
    }
}
