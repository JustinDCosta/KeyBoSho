using System.Diagnostics;
using System.Windows.Automation;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Platform.Hooks;
using KeyboardStudio.Platform.Input;
using KeyboardStudio.Platform.Ipc;
using KeyboardStudio.Platform.OS;

/// <summary>
/// Drives the real app through UI Automation (no mouse or focus needed) while the real engine runs,
/// and verifies the resulting remapping at the OS level with the same downstream recorder hook as
/// the engine test. The app runs off-screen with an isolated settings folder.
/// </summary>
internal static class UiTest
{
    private static int s_pass;
    private static int s_fail;

    public static async Task<int> RunAsync(string[] args)
    {
        var appPath = args.Length > 0 ? args[0] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "KeyboardStudio.App", "bin", "Debug", "net10.0-windows", AppPaths.AppExeName));
        var dir = Path.Combine(Path.GetTempPath(), "ks-ui-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new SettingsStore(dir);
        var pipe = EngineIpc.PipeName(store.Directory);

        var events = new List<string>();
        var gate = new object();
        using var recorder = new KeyboardHookThread("UI.Recorder", (in KeyboardEvent e) =>
        {
            string? tag = e.ExtraInfo switch
            {
                InputTags.Engine => "",
                InputTags.Macro => "[m]",
                InputTags.TestHarness => "[t]",
                _ => null,
            };
            if (tag is null) return false;
            lock (gate) events.Add($"{KeyCatalog.IdOf(e.Key)}{(e.Down ? "v" : "^")}{tag}");
            return true;
        });
        recorder.Start();

        List<string> Collect(int ms = 400)
        {
            Thread.Sleep(ms);
            lock (gate)
            {
                var c = events.ToList();
                events.Clear();
                return c;
            }
        }

        void Inject(params (ushort K, bool D)[] strokes)
        {
            foreach (var (k, d) in strokes)
            {
                InputInjector.SendKey(k, d, InputTags.TestHarness);
                Thread.Sleep(20);
            }
        }

        Process? app = null;
        try
        {
            Console.WriteLine($"App:      {appPath}");
            Console.WriteLine($"Settings: {dir}");
            app = Process.Start(new ProcessStartInfo(appPath, $"--settings \"{dir}\" --background") { UseShellExecute = false })!;
            var window = await Wait(() => FindWindow(app.Id), 15000);
            Check("app window is exposed to UI Automation", window is not null);
            if (window is null) return 1;

            var running = await Wait(() => Find(window, "Remapping on"), 15000);
            Check("app starts the engine and reports \"Remapping on\"", running is not null);
            var status = await EngineClient.GetStatusAsync(pipe);
            Check("engine uses the app's settings folder", status?.SettingsDirectory == store.Directory, status?.SettingsDirectory ?? "(no engine)");

            // --- Add a key remap through the dialog, recording keys --------------------------
            Select(await Wait(() => Find(window, "Key remaps", ControlType.ListItem), 5000));
            Invoke(await Wait(() => Find(window, "Add remap", ControlType.Button), 3000));
            var records = await Wait(() => FindAll(window, "Record keys", 2), 3000);
            Check("remap dialog opens with two key recorders", records is { Count: 2 });
            Invoke(records![0]);
            await Wait(() => Find(window, "Press a key…"), 3000);
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            Check("recording captures the physical key F13", await Wait(() => Find(window, "F13", ControlType.Text), 2000) is not null);
            Invoke(records[1]);
            await Wait(() => Find(window, "Press a key…"), 3000);
            Inject((0x7D, true), (0x7D, false)); // F14
            Check("recording captures the target key F14", await Wait(() => Find(window, "F14", ControlType.Text), 2000) is not null);
            Check("captured keys never reached other apps", Collect(100).Count == 0);
            Invoke(await Wait(() => Find(window, "Add", ControlType.Button), 5000));

            var saved = await Wait(() => store.Load().Document.ActiveProfile.KeyRemaps.FirstOrDefault(), 3000);
            Check("remap saved to settings as F13 -> F14", saved is { From: KeyCodes.F13 } && saved.To?.Key == 0x7D);
            Thread.Sleep(600); // engine reload
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("engine applies the new remap at OS level", "F14v F14^", Collect());

            // --- Add a shortcut: Ctrl+F15 sends F16 -----------------------------------------
            Select(await Wait(() => Find(window, "Shortcuts", ControlType.ListItem), 5000));
            Invoke(await Wait(() => Find(window, "Add shortcut", ControlType.Button), 3000));
            var recorders = await Wait(() => FindAll(window, "Record keys", 2), 3000);
            Invoke(recorders![0]);
            await Wait(() => Find(window, "Press a key combination…"), 3000);
            Inject((KeyCodes.LeftCtrl, true), (0x7E, true), (0x7E, false), (KeyCodes.LeftCtrl, false));
            Check("recording captures the combination Ctrl + F15", await Wait(() => Find(window, "F15", ControlType.Text), 2000) is not null);
            Invoke(recorders[1]);
            await Wait(() => Find(window, "Press a key combination…"), 3000);
            Inject((0x7F, true), (0x7F, false));
            await Wait(() => Find(window, "F16", ControlType.Text), 2000);
            Invoke(await Wait(() => Find(window, "Add", ControlType.Button), 5000));
            var rule = await Wait(() => store.Load().Document.ActiveProfile.Shortcuts.FirstOrDefault(), 3000);
            Check("shortcut saved as Ctrl+F15 -> F16", rule?.Trigger.ToId() == "Ctrl+F15" && rule.Action.Keys?.ToId() == "F16", rule?.Trigger.ToId());
            Thread.Sleep(600);
            Inject((KeyCodes.LeftCtrl, true), (0x7E, true), (0x7E, false), (KeyCodes.LeftCtrl, false));
            var sc = Collect();
            Check("shortcut fires at OS level (F16 sent, F15 swallowed)", sc.Contains("F16v") && sc.Contains("F16^") && !sc.Any(x => x.StartsWith("F15")), string.Join(" ", sc));

            // --- Global toggle in the sidebar ---------------------------------------------
            Toggle(await Wait(() => Find(window, "Remapping enabled", ControlType.CheckBox), 5000));
            var paused = await Wait(async () => (await EngineClient.GetStatusAsync(pipe))?.Paused == true ? true : (bool?)null, 3000);
            Check("sidebar switch pauses the engine", paused == true);
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("paused: F13 passes through", "F13v[t] F13^[t]", Collect());
            Toggle(await Wait(() => Find(window, "Remapping enabled", ControlType.CheckBox), 5000));
            await Wait(async () => (await EngineClient.GetStatusAsync(pipe))?.Paused == false ? true : (bool?)null, 3000);
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("resumed: F13 is remapped again", "F14v F14^", Collect());

            // --- Emergency stop is reflected in the app -------------------------------------
            Inject((KeyCodes.LeftShift, true), (KeyCodes.RightShift, true), (KeyCodes.Escape, true), (KeyCodes.Escape, false), (KeyCodes.RightShift, false), (KeyCodes.LeftShift, false));
            Console.WriteLine("        recorder saw: " + string.Join(" ", Collect()));
            Check("emergency stop shows \"Remapping paused\" in the app", await Wait(() => Find(window, "Remapping paused"), 4000) is not null);
            Toggle(await Wait(() => Find(window, "Remapping enabled", ControlType.CheckBox), 5000));
            Check("app can resume after an emergency stop", await Wait(() => Find(window, "Remapping on"), 4000) is not null);

            // --- Visual keyboard reflects the mapping --------------------------------------
            Select(await Wait(() => Find(window, "Keyboard", ControlType.ListItem), 5000));
            var legend = await Wait(() => Find(window, "Remapped (1)"), 3000);
            Check("keyboard page counts the new remap", legend is not null);
            var capsKey = await Wait(() => Find(window, "Caps Lock", ControlType.Button), 3000);
            Check("visual keyboard keys are accessible buttons", capsKey is not null);

            // --- Safe reset ------------------------------------------------------------------
            Select(await Wait(() => Find(window, "Settings", ControlType.ListItem), 5000));
            Invoke(await Wait(() => Find(window, "Reset\u2026", ControlType.Button), 5000));
            Invoke(await Wait(() => Find(window, "Reset everything", ControlType.Button), 5000));
            var resetDone = await Wait(() => store.Load().Document.ActiveProfile.KeyRemaps.Count == 0 ? "ok" : null, 5000);
            Check("reset removes all remaps", resetDone is not null);
            var backup = Directory.Exists(store.SnapshotDirectory) ? Directory.GetFiles(store.SnapshotDirectory, "*before-reset*.json").FirstOrDefault() : null;
            Check("reset first saves a backup that still contains the remap", backup is not null && File.ReadAllText(backup).Contains("\"from\": \"F13\""), backup ?? "(no backup)");
            Thread.Sleep(700);
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("after reset, F13 behaves normally", "F13v[t] F13^[t]", Collect());
            store.RestoreFrom(backup!);
            Thread.Sleep(900);
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("restoring the backup brings the remap back", "F14v F14^", Collect());

            // --- Closing the app leaves the engine running ----------------------------------
            ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
            Check("app closes", app.WaitForExit(5000));
            Inject((KeyCodes.F13, true), (KeyCodes.F13, false));
            CheckEqual("engine keeps remapping after the app closes", "F14v F14^", Collect());
        }
        finally
        {
            await EngineClient.SendAsync(pipe, EngineCommands.Shutdown);
            Thread.Sleep(500);
            if (app is { HasExited: false }) app.Kill();
            foreach (var p in Process.GetProcessesByName("KeyboardStudio.Engine"))
            {
                // Only kill an engine started for this test's settings folder.
                if (!EngineIpc.IsEngineRunning(dir)) break;
                try { if (p.StartTime > DateTime.Now.AddMinutes(-5)) p.Kill(); } catch (InvalidOperationException) { }
            }

            recorder.Dispose();
            var log = Path.Combine(dir, "logs", "engine.log");
            if (s_fail > 0 && File.Exists(log))
            {
                Console.WriteLine("---- engine.log ----");
                foreach (var line in File.ReadLines(log)) Console.WriteLine(line);
            }

            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        await RealLaunchAsync(appPath, events, gate);

        Console.WriteLine();
        Console.WriteLine(s_fail == 0 ? $"ALL {s_pass} UI CHECKS PASSED" : $"{s_fail} FAILED, {s_pass} passed");
        return s_fail == 0 ? 0 : 1;
    }

    /// <summary>
    /// Real launch path: no --settings or --background (settings folder redirected with
    /// KEYBOARDSTUDIO_HOME), visible window, startup registration managed by app and engine.
    /// </summary>
    private static async Task RealLaunchAsync(string appPath, List<string> events, object gate)
    {
        Console.WriteLine("Real launch path");
        if (StartupManager.GetRunKeyCommand() is { } existing)
        {
            Console.WriteLine($"  SKIP  a Keyboard Studio startup entry already exists ({existing}); not touching it");
            return;
        }

        var home = Path.Combine(Path.GetTempPath(), "ks-home-" + Guid.NewGuid().ToString("N")[..8]);
        var psi = new ProcessStartInfo(appPath) { UseShellExecute = false };
        psi.Environment["KEYBOARDSTUDIO_HOME"] = home;
        Process? app = null;
        try
        {
            app = Process.Start(psi)!;
            var window = await Wait(() => FindWindow(app.Id), 15000);
            Check("app starts normally (visible window)", window is not null);
            if (window is null) return;
            await Wait(() => Find(window, "Remapping on"), 15000);

            // Capture only this window's own pixels (never other windows that may overlap it).
            var hwnd = new IntPtr(window.Current.NativeWindowHandle);
            var rect = window.Current.BoundingRectangle;
            var shot = Path.Combine(Path.GetTempPath(), "ks-real-window.png");
            using (var bmp = new System.Drawing.Bitmap((int)rect.Width, (int)rect.Height))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    var dc = g.GetHdc();
                    PrintWindow(hwnd, dc, 2); // PW_RENDERFULLCONTENT
                    g.ReleaseHdc(dc);
                }

                bmp.Save(shot);
            }

            Console.WriteLine($"        screenshot: {shot}");

            if (GetForegroundWindow() == hwnd)
            {
                InputInjector.SendKey(0x74, true, InputTags.TestHarness);
                InputInjector.SendKey(0x74, false, InputTags.TestHarness);
                Check("pressing a key selects it on the visual keyboard", await Wait(() => FindContains(window, "VK 0x74", ControlType.Text), 3000) is not null);
            }
            else
            {
                Console.WriteLine("  SKIP  key-finder check: Windows did not give the new window focus");
            }

            lock (gate) events.Clear();
            Select(await Wait(() => Find(window, "Settings", ControlType.ListItem), 5000));
            var startup = await Wait(() => Find(window, "Start with Windows", ControlType.CheckBox), 5000);
            Toggle(startup);
            var expected = $"\"{Path.Combine(Path.GetDirectoryName(appPath)!, AppPaths.EngineExeName)}\" {StartupManager.StartupArgument}";
            var registered = await Wait(() => StartupManager.GetRunKeyCommand(), 3000);
            Check("Start with Windows registers the engine in the Run key", registered == expected, registered ?? "(missing)");
            Toggle(startup);
            Thread.Sleep(1200);
            Check("turning it off removes the Run key entry", StartupManager.GetRunKeyCommand() is null);
            ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
            app.WaitForExit(5000);
        }
        finally
        {
            if (StartupManager.GetRunKeyCommand() is { } cmd && cmd.Contains(Path.GetDirectoryName(appPath)!, StringComparison.OrdinalIgnoreCase))
                StartupManager.UnregisterRunKey();
            await EngineClient.SendAsync(EngineIpc.PipeName(home), EngineCommands.Shutdown);
            Thread.Sleep(500);
            if (app is { HasExited: false }) app.Kill();
            try { Directory.Delete(home, true); } catch (IOException) { }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { s_pass++; Console.WriteLine($"  PASS  {name}"); }
        else { s_fail++; Console.WriteLine($"  FAIL  {name} {detail}"); }
    }

    private static void CheckEqual(string name, string expected, List<string> actual)
    {
        var got = string.Join(" ", actual);
        Check(name, got == expected, $"\n        expected: {expected}\n        actual:   {got}");
    }

    private static async Task<T?> Wait<T>(Func<T?> probe, int timeoutMs) where T : class
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                var v = probe();
                if (v is not null) return v;
            }
            catch (ElementNotAvailableException)
            {
            }

            await Task.Delay(100);
        }

        return null;
    }

    private static async Task<bool?> Wait(Func<Task<bool?>> probe, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var v = await probe();
            if (v is not null) return v;
            await Task.Delay(100);
        }

        return null;
    }

    private static AutomationElement? FindWindow(int pid) =>
        AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)));

    private static AutomationElement? Find(AutomationElement root, string name, ControlType? type = null)
    {
        Condition c = new PropertyCondition(AutomationElement.NameProperty, name);
        if (type is not null) c = new AndCondition(c, new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        return root.FindFirst(TreeScope.Descendants, c);
    }

    private static AutomationElement? FindContains(AutomationElement root, string fragment, ControlType? type = null)
    {
        foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type ?? ControlType.Button)))
            if (e.Current.Name.Contains(fragment, StringComparison.Ordinal)) return e;
        return null;
    }

    private static List<AutomationElement>? FindAll(AutomationElement root, string name, int expected)
    {
        var all = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name)).Cast<AutomationElement>().ToList();
        return all.Count >= expected ? all : null;
    }

    private static void Invoke(AutomationElement? e)
    {
        if (e is null) throw new InvalidOperationException("Element not found.");
        var sw = Stopwatch.StartNew();
        while (!e.Current.IsEnabled && sw.ElapsedMilliseconds < 3000) Thread.Sleep(50);
        ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(150);
    }

    private static void Select(AutomationElement? e)
    {
        if (e is null) throw new InvalidOperationException("List item not found.");
        ((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        Thread.Sleep(200);
    }

    private static void Toggle(AutomationElement? e)
    {
        if (e is null) throw new InvalidOperationException("Toggle not found.");
        ((TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Thread.Sleep(200);
    }
}
