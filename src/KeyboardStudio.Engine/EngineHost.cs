using System.Reflection;
using Timer = System.Threading.Timer;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Platform.Hooks;
using KeyboardStudio.Platform.Input;
using KeyboardStudio.Platform.Ipc;
using KeyboardStudio.Platform.OS;

namespace KeyboardStudio.Engine;

/// <summary>
/// Wires the remapping state machine to Windows: the low-level hook thread, input injection,
/// foreground tracking for application profiles, settings reloads, the IPC server and the
/// watchdog that re-installs the hook if Windows silently removed it.
/// </summary>
internal sealed class EngineHost : IRemapOutput, IDisposable
{
    private readonly SettingsStore _store;
    private readonly FileLog _log;
    private readonly EngineOptions _options;
    private readonly KeyboardHookThread _hook;
    private readonly RemapProcessor _processor;
    private readonly ActionRunner _actions;
    private readonly Dictionary<(Guid, Guid?), CompiledProfile> _compiled = [];
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly string _pipeName;
    private WindowEventWatcher? _windows;
    private EngineServer? _server;
    private FileSystemWatcher? _watcher;
    private Timer? _reloadTimer;
    private Timer? _watchdog;
    private SettingsDocument _settings = SettingsDocument.CreateDefault();
    private volatile bool _heartbeatSeen;
    private volatile bool _disposed;

    // Snapshot fields read by the IPC thread (written on the hook thread).
    private volatile string? _foregroundProcess;
    private volatile bool _foregroundUnreachable;
    private volatile string? _matchedApp;
    private volatile string? _settingsMessage;
    private volatile string? _startupMessage;
    private volatile string? _lastError;

    public EngineHost(SettingsStore store, FileLog log, EngineOptions options)
    {
        _store = store;
        _log = log;
        _options = options;
        _pipeName = EngineIpc.PipeName(store.Directory);
        _processor = new RemapProcessor(this);
        _processor.EmergencyStop += OnEmergencyStop;
        _hook = new KeyboardHookThread("KeyboardStudio.Hook", OnKey);
        _hook.HandlerError += ex =>
        {
            _lastError = ex.Message;
            _log.Error("Key handler failed", ex);
        };
        _actions = new ActionRunner(token => _hook.Post(() => _processor.CompleteAction(token)), log);
    }

    /// <summary>Raised (on an arbitrary thread) when status shown in the tray may have changed.</summary>
    public event Action? StateChanged;

    /// <summary>Raised (on an arbitrary thread) to show a notification: title, message.</summary>
    public event Action<string, string>? Notify;

    /// <summary>Raised when a client asked the engine to exit.</summary>
    public event Action? ShutdownRequested;

    public SettingsDocument Settings => _settings;

    public bool Paused => _processor.Paused;

    public CompiledProfile EffectiveProfile => _processor.Profile;

    public string? MatchedApp => _matchedApp;

    public bool ForegroundUnreachable => _foregroundUnreachable;

    public SettingsStore Store => _store;

    public void Start()
    {
        var load = _store.Load();
        _settings = load.Document;
        _settingsMessage = load.Message;
        if (load.Message is not null) _log.Warn(load.Message);

        _hook.Start();
        _log.Info($"Keyboard hook installed (elevated: {ProcessInfo.IsCurrentProcessElevated}, settings: {_store.Directory}).");

        var initial = _settings;
        _hook.Post(() =>
        {
            _windows = new WindowEventWatcher(OnForeground, OnDesktopSwitch);
            ApplySettings(initial);
            OnForeground(ProcessInfo.GetForegroundOwner()?.Window ?? 0);
        });

        _server = new EngineServer(_pipeName, HandleRequest);
        _server.Error += ex => _log.Error("IPC server error", ex);

        Directory.CreateDirectory(_store.Directory);
        _watcher = new FileSystemWatcher(_store.Directory, SettingsStore.FileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _watcher.Changed += (_, _) => ScheduleReload();
        _watcher.Created += (_, _) => ScheduleReload();
        _watcher.Renamed += (_, _) => ScheduleReload();
        _watcher.Error += (_, e) =>
        {
            _log.Warn($"Settings watcher error: {e.GetException().Message}");
            ScheduleReload();
        };
        _watcher.EnableRaisingEvents = true;

        _watchdog = new Timer(_ => WatchdogTick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        ApplyStartupRegistration(_settings);
        if (load.Message is not null) Notify?.Invoke("Settings restored", load.Message);
    }

    // ---- Hook thread -------------------------------------------------------------------------

    private bool OnKey(in KeyboardEvent e)
    {
        var extra = e.ExtraInfo;
        if (InputTags.IsOurs(extra))
        {
            if (extra == InputTags.Heartbeat)
            {
                _heartbeatSeen = true;
                return true;
            }

            if (extra == InputTags.Macro) _processor.ObserveInjected(e.Key, e.Down);
            return false;
        }

        if (e.IsAltGrControl) return false;
        return _processor.Process(e.Key, e.Down);
    }

    private void OnForeground(nint hwnd)
    {
        var owner = ProcessInfo.Describe(hwnd);
        if (owner is null) return;
        var unreachable = !owner.IsReachable;
        var changed = owner.ProcessName != _foregroundProcess || unreachable != _foregroundUnreachable;
        _foregroundProcess = owner.ProcessName;
        _foregroundUnreachable = unreachable;
        UpdateEffectiveProfile();
        if (changed) StateChanged?.Invoke();
    }

    private void OnDesktopSwitch()
    {
        // Key releases may have happened on the secure desktop where our hook is blind.
        _processor.Reset(ResetMode.Forget);
        _actions.CancelAll();
        Task.Delay(300).ContinueWith(_ => _hook.Post(ReleaseStaleModifiers));
    }

    private void ReleaseStaleModifiers()
    {
        foreach (var vk in Modifiers.SidedKeys)
        {
            if (_processor.IsPhysicallyDown(vk) || !InputInjector.IsKeyDown(vk)) continue;
            InputInjector.SendKey(vk, false, InputTags.Engine);
            _log.Info($"Released stale {KeyCatalog.NameOf(vk)} after a desktop switch.");
        }
    }

    private void ApplySettings(SettingsDocument doc)
    {
        _settings = doc;
        _compiled.Clear();
        var paused = !doc.RemappingEnabled;
        if (paused && !_processor.Paused) _actions.CancelAll();
        _processor.SetPaused(paused);
        UpdateEffectiveProfile(force: true);
        StateChanged?.Invoke();
    }

    private void UpdateEffectiveProfile(bool force = false)
    {
        var resolved = ProfileResolver.Resolve(_settings, _foregroundProcess);
        var key = (resolved.Primary.Id, resolved.Inherited?.Id);
        if (!_compiled.TryGetValue(key, out var compiled))
        {
            compiled = CompiledProfile.Compile(resolved.Primary, resolved.Inherited);
            _compiled[key] = compiled;
        }

        var previous = _processor.Profile;
        _processor.Profile = compiled;
        _matchedApp = resolved.MatchedApp;
        if (force || previous.Id != compiled.Id || previous.InheritedId != compiled.InheritedId)
        {
            _log.Info(resolved.MatchedApp is null
                ? $"Applied profile \"{compiled.Name}\" ({compiled.RemapCount} remaps, {compiled.ShortcutCount} shortcuts)."
                : $"Applied profile \"{compiled.Name}\" for {resolved.MatchedApp}.");
            StateChanged?.Invoke();
        }
    }

    private void OnEmergencyStop()
    {
        _actions.CancelAll();
        _log.Warn("Emergency shortcut pressed; remapping paused.");
        Task.Run(() => PersistEnabled(false));
        Notify?.Invoke("Remapping paused", "Left Shift + Right Shift + Esc paused all remapping. Resume it from the tray icon or from Keyboard Studio.");
        StateChanged?.Invoke();
    }

    // ---- IRemapOutput (called on the hook thread) -------------------------------------------

    void IRemapOutput.Send(ReadOnlySpan<KeyStroke> strokes) => InputInjector.Send(strokes, InputTags.Engine);

    void IRemapOutput.Dispatch(ShortcutRule rule, int token)
    {
        switch (rule.Action.Kind)
        {
            case ActionKind.ToggleRemapping:
            {
                var pause = !_processor.Paused;
                if (pause) _actions.CancelAll();
                _processor.SetPaused(pause);
                Task.Run(() => PersistEnabled(!pause));
                Notify?.Invoke(pause ? "Remapping paused" : "Remapping resumed", pause ? "All keys behave normally until you resume." : $"Profile \"{_processor.Profile.Name}\" is active.");
                StateChanged?.Invoke();
                if (token != 0) _processor.CompleteAction(token);
                break;
            }

            case ActionKind.SwitchProfile when rule.Action.ProfileId is Guid id:
            {
                var target = _settings.FindProfile(id);
                if (target is not null)
                {
                    Task.Run(() => SetActiveProfile(id));
                    Notify?.Invoke("Profile changed", $"\"{target.Name}\" is now the active profile.");
                }

                if (token != 0) _processor.CompleteAction(token);
                break;
            }

            default:
                _actions.Enqueue(rule, token);
                break;
        }
    }

    // ---- Settings ----------------------------------------------------------------------------

    private void ScheduleReload(int delayMs = 150)
    {
        if (_disposed) return;
        _reloadTimer ??= new Timer(_ => ReloadNow());
        _reloadTimer.Change(delayMs, Timeout.Infinite);
    }

    private void ReloadNow()
    {
        if (_disposed) return;
        try
        {
            var load = _store.Load();
            _settingsMessage = load.Message;
            if (load.Message is not null) _log.Warn(load.Message);
            var doc = load.Document;
            _hook.Post(() => ApplySettings(doc));
            ApplyStartupRegistration(doc);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _log.Error("Reloading settings failed", ex);
        }
    }

    public void PersistEnabled(bool enabled)
    {
        try
        {
            _store.Update(d => d.RemappingEnabled = enabled);
        }
        catch (Exception ex)
        {
            _log.Error("Saving the remapping state failed", ex);
        }
    }

    public void SetActiveProfile(Guid id)
    {
        try
        {
            _store.Update(d =>
            {
                if (d.FindProfile(id) is not null) d.ActiveProfileId = id;
            });
        }
        catch (Exception ex)
        {
            _log.Error("Saving the active profile failed", ex);
        }
    }

    private void ApplyStartupRegistration(SettingsDocument doc)
    {
        if (!_options.ManageStartup) return;
        var exe = Environment.ProcessPath ?? AppPaths.EngineExecutable;
        var message = StartupManager.Apply(doc.StartWithWindows, doc.RunElevated, exe);
        _startupMessage = message;
        if (message is not null) _log.Warn($"Startup registration: {message}");
    }

    // ---- Watchdog ----------------------------------------------------------------------------

    private void WatchdogTick()
    {
        if (_disposed || !_hook.IsInstalled) return;
        if (Environment.TickCount64 - _hook.LastEventTick < 30_000) return;
        if (_foregroundUnreachable) return; // the hook is legitimately blind while an elevated app has focus
        if (InputInjector.MillisecondsSinceLastInput() > 5_000) return; // idle: nothing to verify, don't disturb idle timers

        _heartbeatSeen = false;
        InputInjector.SendKey(KeyCodes.MaskKey, true, InputTags.Heartbeat);
        InputInjector.SendKey(KeyCodes.MaskKey, false, InputTags.Heartbeat);
        Thread.Sleep(500);
        if (_heartbeatSeen || _disposed) return;

        _log.Warn("Keyboard hook stopped receiving input; re-installing it.");
        _hook.Post(() =>
        {
            try
            {
                _processor.Reset(ResetMode.Pause);
                _hook.Reinstall();
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _log.Error("Re-installing the keyboard hook failed", ex);
            }
        });
    }

    // ---- IPC ---------------------------------------------------------------------------------

    private EngineResponse HandleRequest(EngineRequest request)
    {
        switch (request.Command)
        {
            case EngineCommands.Status:
                return new EngineResponse { Ok = true, Status = BuildStatus() };
            case EngineCommands.Reload:
                ScheduleReload(0);
                return new EngineResponse { Ok = true };
            case EngineCommands.Shutdown:
                Task.Run(() => ShutdownRequested?.Invoke());
                return new EngineResponse { Ok = true };
            case EngineCommands.ReinstallHook:
                _hook.Post(() => _hook.Reinstall());
                return new EngineResponse { Ok = true };
            case EngineCommands.ApplyStartup:
            {
                var doc = _store.Load().Document;
                var exe = Environment.ProcessPath ?? AppPaths.EngineExecutable;
                var message = StartupManager.Apply(doc.StartWithWindows, doc.RunElevated, exe);
                _startupMessage = message;
                return new EngineResponse { Ok = message is null, Error = message };
            }

            default:
                return new EngineResponse { Error = $"Unknown command '{request.Command}'." };
        }
    }

    public EngineStatus BuildStatus()
    {
        var settings = _settings;
        var effective = _processor.Profile;
        return new EngineStatus
        {
            ProcessId = Environment.ProcessId,
            Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0",
            StartedAt = _startedAt,
            IsElevated = ProcessInfo.IsCurrentProcessElevated,
            HookInstalled = _hook.IsInstalled,
            HookReinstalls = _hook.ReinstallCount,
            RemappingEnabled = settings.RemappingEnabled,
            Paused = _processor.Paused,
            ActiveProfileId = settings.ActiveProfile.Id,
            ActiveProfileName = settings.ActiveProfile.Name,
            EffectiveProfileId = effective.Id,
            EffectiveProfileName = effective.Name,
            MatchedApp = _matchedApp,
            ForegroundProcess = _foregroundProcess,
            ForegroundUnreachable = _foregroundUnreachable,
            SettingsMessage = _settingsMessage,
            StartupMessage = _startupMessage,
            LastError = _lastError,
            SettingsDirectory = _store.Directory,
        };
    }

    /// <summary>Best-effort release of injected keys from a crash handler (any thread).</summary>
    public void EmergencyRelease()
    {
        try
        {
            _processor.Reset(ResetMode.Pause);
        }
        catch
        {
            // Process is going down anyway.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watchdog?.Dispose();
        _reloadTimer?.Dispose();
        _watcher?.Dispose();
        _server?.Dispose();
        _actions.Dispose();

        using var done = new ManualResetEventSlim();
        _hook.Post(() =>
        {
            try
            {
                _processor.Reset(ResetMode.Pause); // never leave injected keys held down
                _windows?.Dispose();
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait(TimeSpan.FromSeconds(2));
        _hook.Dispose();
        _log.Info("Engine stopped.");
        _log.Flush();
    }
}
