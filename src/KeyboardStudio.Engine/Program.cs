using System.Diagnostics;
using System.Windows.Forms;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Platform.Ipc;
using KeyboardStudio.Platform.OS;
using Microsoft.Win32;

namespace KeyboardStudio.Engine;

internal sealed class EngineOptions
{
    public string? SettingsDirectory { get; private set; }
    public bool ShowTray { get; private set; } = true;
    public int? ExitAfterSeconds { get; private set; }

    /// <summary>Startup registration is only managed for the real settings location, never for test instances.</summary>
    public bool ManageStartup => SettingsDirectory is null;

    public static EngineOptions Parse(string[] args)
    {
        var o = new EngineOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--settings" when i + 1 < args.Length:
                    o.SettingsDirectory = args[++i];
                    break;
                case "--no-tray":
                    o.ShowTray = false;
                    break;
                case "--exit-after" when i + 1 < args.Length && int.TryParse(args[i + 1], out var s):
                    o.ExitAfterSeconds = s;
                    i++;
                    break;
            }
        }

        return o;
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = EngineOptions.Parse(args);
        var store = new SettingsStore(options.SettingsDirectory ?? SettingsStore.DefaultDirectory);

        using var mutex = new Mutex(true, EngineIpc.MutexName(store.Directory), out var createdNew);
        if (!createdNew) return 0; // an engine for these settings is already running

        var logDir = options.SettingsDirectory is null ? AppPaths.LogDirectory : Path.Combine(store.Directory, "logs");
        var log = new FileLog(Path.Combine(logDir, "engine.log"));
        log.Info($"Engine starting: {Environment.ProcessPath} {string.Join(' ', args)}");

        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        EngineHost? host = null;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log.Error("Unhandled exception; releasing keys and exiting", e.ExceptionObject as Exception);
            host?.EmergencyRelease();
        };
        Application.ThreadException += (_, e) => log.Error("UI thread exception", e.Exception);

        var context = new ApplicationContext();
        TrayController? tray = null;
        var exiting = 0;
        void Exit()
        {
            if (Interlocked.Exchange(ref exiting, 1) == 1) return;
            context.ExitThread();
        }

        try
        {
            host = new EngineHost(store, log, options);
            host.ShutdownRequested += () => SynchronizationContextPost(context, Exit);
            SessionSwitchEventHandler onSession = (_, e) =>
            {
                if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
                    log.Info($"Session event: {e.Reason}.");
            };
            SystemEvents.SessionSwitch += onSession;

            // A WindowsFormsSynchronizationContext must exist before the tray subscribes to events.
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            s_ui = SynchronizationContext.Current;

            host.Start();
            if (options.ShowTray) tray = new TrayController(host, Exit);

            using var exitTimer = options.ExitAfterSeconds is int seconds
                ? new System.Threading.Timer(_ => SynchronizationContextPost(context, Exit), null, TimeSpan.FromSeconds(seconds), Timeout.InfiniteTimeSpan)
                : null;

            Application.Run(context);
            SystemEvents.SessionSwitch -= onSession;
            return 0;
        }
        catch (Exception ex)
        {
            log.Error("Engine failed to start", ex);
            if (options.ShowTray)
                MessageBox.Show($"The Keyboard Studio engine could not start:\n\n{ex.Message}", "Keyboard Studio", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            tray?.Dispose();
            host?.Dispose();
        }
    }

    private static SynchronizationContext? s_ui;

    private static void SynchronizationContextPost(ApplicationContext context, Action action)
    {
        if (s_ui is not null) s_ui.Post(_ => action(), null);
        else action();
    }
}
