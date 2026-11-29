using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KeyboardStudio.App.Services;
using KeyboardStudio.App.ViewModels;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Storage;

namespace KeyboardStudio.App;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private AppState? _state;
    private MainWindow? _window;

    /// <summary>Development mode that renders every page to PNG and exits (no hooks, no engine).</summary>
    public static bool IsRenderMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? Arg(string name)
        {
            var i = Array.FindIndex(e.Args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }

        var settingsDir = Arg("--settings");
        var renderDir = Arg("--render");
        IsRenderMode = renderDir is not null;
        var store = new SettingsStore(settingsDir ?? SettingsStore.DefaultDirectory);

        if (!IsRenderMode && !AcquireSingleInstance(store.Directory))
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show($"Something went wrong: {args.Exception.Message}", "Keyboard Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        if (IsRenderMode) SeedSampleData(store);

        _state = new AppState(store, connectToEngine: !IsRenderMode);
        ApplyTheme(_state.Settings.Theme);
        AppServices.State = _state;
        AppServices.Dialogs = new DialogService();
        AppServices.Capture = new KeyCaptureService();

        var vm = new MainViewModel(_state, AppServices.Dialogs);
        _window = new MainWindow(vm);
        MainWindow = _window;

        if (IsRenderMode)
        {
            _ = RenderAllSafeAsync(vm, renderDir!);
            return;
        }

        if (e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase))
        {
            // Test mode: fully functional but off-screen and without taking focus.
            _window.ShowActivated = false;
            _window.ShowInTaskbar = false;
            _window.WindowStartupLocation = WindowStartupLocation.Manual;
            _window.Left = -20000;
            _window.Top = -20000;
        }

        _window.Show();
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            var error = await _state.EnsureEngineRunningAsync(allowElevationPrompt: false);
            if (error is not null) await AppServices.Dialogs.AlertAsync("The engine is not running", error);
        });
    }

    public void ApplyTheme(ThemePreference theme)
    {
        ThemeMode = theme switch
        {
            ThemePreference.Light => ThemeMode.Light,
            ThemePreference.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }

    private bool AcquireSingleInstance(string settingsDirectory)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settingsDirectory.ToUpperInvariant())), 0, 6);
        var name = $@"Local\KeyboardStudio.App.{hash}";
        _instanceMutex = new Mutex(true, name, out var created);
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        if (!created)
        {
            _activateEvent.Set();
            return false;
        }

        var thread = new Thread(() =>
        {
            while (_activateEvent.WaitOne())
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_window is null) return;
                    if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                    _window.Show();
                    _window.Activate();
                    _window.Topmost = true;
                    _window.Topmost = false;
                    _window.Focus();
                });
            }
        })
        { IsBackground = true, Name = "KeyboardStudio.Activate" };
        thread.Start();
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _state?.Dispose();
        _instanceMutex?.Dispose();
        _activateEvent?.Dispose();
        base.OnExit(e);
    }

    // ---- Render mode (development) -----------------------------------------------------------

    private static void SeedSampleData(SettingsStore store)
    {
        if (File.Exists(store.FilePath)) return;
        var doc = SettingsDocument.CreateDefault();
        var main = doc.Profiles[0];
        main.KeyRemaps.Add(new KeyRemap { From = KeyCodes.CapsLock, To = KeyChord.Parse("LeftCtrl") });
        main.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Apps, To = null });
        main.KeyRemaps.Add(new KeyRemap { From = KeyCodes.RightAlt, To = KeyChord.Parse("Ctrl+Shift+Escape") });
        main.KeyRemaps.Add(new KeyRemap { From = KeyCodes.Insert, To = null, Enabled = false });
        main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+J"), Action = new RuleAction { Kind = ActionKind.SendKeys, Keys = KeyChord.Parse("Down") } });
        main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+K"), Action = new RuleAction { Kind = ActionKind.SendKeys, Keys = KeyChord.Parse("Up") } });
        main.Shortcuts.Add(new ShortcutRule { Name = "Email signature", Trigger = KeyChord.Parse("Ctrl+Alt+S"), Action = new RuleAction { Kind = ActionKind.TypeText, Text = "Best regards,\nAlex Morgan" } });
        main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("F9"), Action = new RuleAction { Kind = ActionKind.Launch, Target = @"C:\Windows\System32\calc.exe" } });
        main.Shortcuts.Add(new ShortcutRule
        {
            Name = "Duplicate line",
            Trigger = KeyChord.Parse("Ctrl+Shift+D"),
            Action = new RuleAction
            {
                Kind = ActionKind.Macro,
                Steps =
                [
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Home") },
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Shift+End") },
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Ctrl+C") },
                    new MacroStep { Kind = MacroStepKind.Delay, DelayMs = 50 },
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("End") },
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Enter") },
                    new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("Ctrl+V") },
                ],
            },
        });
        var gaming = new Profile { Name = "Gaming" };
        gaming.KeyRemaps.Add(new KeyRemap { From = KeyCodes.LeftWin, To = null });
        main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+Alt+G"), Action = new RuleAction { Kind = ActionKind.SwitchProfile, ProfileId = gaming.Id } });
        main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+Alt+Pause"), Action = new RuleAction { Kind = ActionKind.ToggleRemapping } });
        var code = new Profile { Name = "Code editors", Applications = ["code.exe", "devenv.exe"] };
        code.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("F13"), Action = new RuleAction { Kind = ActionKind.SendKeys, Keys = KeyChord.Parse("Ctrl+Shift+P") } });
        doc.Profiles.Add(gaming);
        doc.Profiles.Add(code);
        store.Save(doc);
    }

    private async Task RenderAllSafeAsync(MainViewModel vm, string outDir)
    {
        try
        {
            await RenderAllAsync(vm, outDir);
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "render-error.txt"), ex.ToString());
            Shutdown(1);
        }
    }

    private async Task RenderAllAsync(MainViewModel vm, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var w = _window!;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -10000;
        w.Top = -10000;
        w.Width = 1320;
        w.Height = 860;
        w.Show();

        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            ApplyTheme(theme);
            w.SetResourceReference(Window.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            foreach (var nav in vm.NavItems.Concat(vm.FooterItems))
            {
                vm.SelectedNav = nav;
                if (nav.Page is KeyboardPageViewModel kb)
                    kb.Selected = kb.Keys.First(k => k.Code == KeyCodes.CapsLock);
                await Settle();
                Save(w, Path.Combine(outDir, $"{theme}-{nav.Title.Replace(' ', '-')}.png"));
            }

            vm.SelectedNav = vm.NavItems[0];
            var profile = AppServices.State.EditingProfile;
            _ = AppServices.Dialogs.ShowAsync(new RemapEditorViewModel(profile, null, KeyCodes.Escape) { });
            await Settle();
            Save(w, Path.Combine(outDir, $"{theme}-Dialog-Remap.png"));
            AppServices.Dialogs.Close(false);

            var macro = profile.Shortcuts.First(s => s.Action.Kind == ActionKind.Macro);
            _ = AppServices.Dialogs.ShowAsync(new ShortcutEditorViewModel(AppServices.State.Settings, profile, macro));
            await Settle();
            Save(w, Path.Combine(outDir, $"{theme}-Dialog-Shortcut.png"));
            AppServices.Dialogs.Close(false);

            _ = AppServices.Dialogs.ConfirmAsync("Reset all settings?", "Every profile, remap and shortcut will be removed and all keys will behave normally. A backup of the current settings is saved first, so you can restore it later.", "Reset everything", destructive: true);
            await Settle();
            Save(w, Path.Combine(outDir, $"{theme}-Dialog-Confirm.png"));
            AppServices.Dialogs.Close(false);
        }

        // Narrow layout check: lay the content out at a fixed size.
        ApplyTheme(ThemePreference.Light);
        var content = (FrameworkElement)w.Content;
        foreach (var (width, height) in new[] { (1000.0, 900.0), (1680.0, 980.0) })
        {
            content.Width = width;
            content.Height = height;
            vm.SelectedNav = vm.NavItems[0];
            await Settle();
            Save(w, Path.Combine(outDir, $"Light-Keyboard-{width}.png"));
        }

        Shutdown();
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(60);
        }
    }

    private static void Save(Window w, string path)
    {
        var root = (FrameworkElement)w.Content;
        root.UpdateLayout();
        const double scale = 1.25;
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle((Brush)w.FindResource("SolidBackgroundFillColorBaseBrush"), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            ctx.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }

        bmp.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }
}
