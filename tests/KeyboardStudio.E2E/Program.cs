// End-to-end test of the real engine at the OS level.
//
// How it works: this process installs its own WH_KEYBOARD_LL hook *before* starting the engine.
// Windows calls low-level hooks newest-first, so the engine sees input first and our recorder sees
// whatever the engine lets through or injects. Test input is injected with SendInput carrying a
// test tag; the engine treats it like physical input. The recorder swallows every tagged event,
// so nothing reaches the focused application. F13-F24 are used because no common app binds them.

using System.Diagnostics;
using System.Text;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;
using KeyboardStudio.Core.Storage;
using KeyboardStudio.Platform.Hooks;
using KeyboardStudio.Platform.Input;
using KeyboardStudio.Platform.Ipc;
using KeyboardStudio.Platform.OS;

if (args.Length > 0 && args[0] == "--ui") return await UiTest.RunAsync(args.Skip(1).ToArray());

var enginePath = args.Length > 0 ? args[0] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "KeyboardStudio.Engine", "bin", "Debug", "net10.0-windows", AppPaths.EngineExeName));
if (!File.Exists(enginePath))
{
    Console.WriteLine($"Engine not found: {enginePath}");
    return 2;
}

var dir = Path.Combine(Path.GetTempPath(), "ks-e2e-" + Guid.NewGuid().ToString("N")[..8]);
var store = new SettingsStore(dir);
var pipe = EngineIpc.PipeName(store.Directory);

// ---- Test profile ------------------------------------------------------------------------------
var doc = SettingsDocument.CreateDefault();
var main = doc.Profiles[0];
main.Name = "E2E";
void Remap(ushort from, string? to) => main.KeyRemaps.Add(new KeyRemap { From = from, To = to is null ? null : KeyChord.Parse(to) });
Remap(KeyCodes.F13, "F14");
Remap(0x7E /* F15 */, null);
Remap(0x7F /* F16 */, "Ctrl+Shift+F17");
Remap(0x81 /* F18 */, "LeftCtrl");
main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("Ctrl+F19"), Action = new RuleAction { Kind = ActionKind.SendKeys, Keys = KeyChord.Parse("F20") } });
main.Shortcuts.Add(new ShortcutRule { Trigger = KeyChord.Parse("F21"), Action = new RuleAction { Kind = ActionKind.TypeText, Text = "ok" } });
main.Shortcuts.Add(new ShortcutRule
{
    Trigger = KeyChord.Parse("Shift+F22"),
    Action = new RuleAction { Kind = ActionKind.Macro, Steps = [new MacroStep { Kind = MacroStepKind.Press, Keys = KeyChord.Parse("F23") }] },
});
var markerScript = Path.Combine(dir, "marker.js");
Directory.CreateDirectory(dir);
File.WriteAllText(markerScript, "var fso = new ActiveXObject('Scripting.FileSystemObject'); fso.CreateTextFile(WScript.Arguments(0), true).Close();");
var launchMarker = Path.Combine(dir, "launched.txt");
main.Shortcuts.Add(new ShortcutRule
{
    Trigger = KeyChord.Parse("Shift+F21"),
    Action = new RuleAction { Kind = ActionKind.Launch, Target = "wscript.exe", Arguments = $"//B //Nologo \"{markerScript}\" \"{launchMarker}\"" },
});
store.Save(doc);

// ---- Recorder ----------------------------------------------------------------------------------
var events = new List<string>();
var gate = new object();
using var recorder = new KeyboardHookThread("E2E.Recorder", (in KeyboardEvent e) =>
{
    string? tag = e.ExtraInfo switch
    {
        InputTags.Engine => "",
        InputTags.Macro => "[m]",
        InputTags.TestHarness => "[t]",
        _ => null,
    };
    if (tag is null) return false; // real user input: leave it alone
    if (e.ExtraInfo == InputTags.Engine && e.VirtualKey == KeyCodes.MaskKey) tag = ""; // mask key
    var name = e.VirtualKey == KeyCodes.Packet ? $"'{(char)e.ScanCode}'" : KeyCatalog.IdOf(e.Key);
    lock (gate) events.Add($"{name}{(e.Down ? "v" : "^")}{tag}");
    return true; // swallow: nothing reaches the focused app
});
recorder.Start();

var failures = 0;
var passes = 0;
Process? engine = null;

void Inject(params (ushort Key, bool Down)[] strokes)
{
    foreach (var (k, d) in strokes)
    {
        InputInjector.SendKey(k, d, InputTags.TestHarness);
        Thread.Sleep(15);
    }
}

(ushort, bool) Dn(ushort k) => (k, true);
(ushort, bool) Up(ushort k) => (k, false);

List<string> Collect(int settleMs = 350)
{
    Thread.Sleep(settleMs);
    lock (gate)
    {
        var copy = events.ToList();
        events.Clear();
        return copy;
    }
}

void Check(string name, string expected, List<string> actual)
{
    var got = string.Join(" ", actual);
    if (got == expected)
    {
        passes++;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        failures++;
        Console.WriteLine($"  FAIL  {name}\n        expected: {expected}\n        actual:   {got}");
    }
}

void CheckTrue(string name, bool ok, string detail = "")
{
    if (ok) { passes++; Console.WriteLine($"  PASS  {name}"); }
    else { failures++; Console.WriteLine($"  FAIL  {name} {detail}"); }
}

async Task<EngineStatus?> WaitStatus(Func<EngineStatus, bool> predicate, int timeoutMs = 4000)
{
    var sw = Stopwatch.StartNew();
    EngineStatus? last = null;
    while (sw.ElapsedMilliseconds < timeoutMs)
    {
        last = await EngineClient.GetStatusAsync(pipe, 1000);
        if (last is not null && predicate(last)) return last;
        await Task.Delay(100);
    }

    return last;
}

try
{
    Console.WriteLine($"Engine:   {enginePath}");
    Console.WriteLine($"Settings: {dir}");
    engine = Process.Start(new ProcessStartInfo(enginePath, $"--settings \"{dir}\" --no-tray --exit-after 180") { UseShellExecute = false });
    var status = await WaitStatus(s => s.HookInstalled);
    CheckTrue("engine starts and installs its hook", status is { HookInstalled: true }, status is null ? "(no IPC response)" : "");
    if (status is null) return 1;
    Console.WriteLine($"          pid {status.ProcessId}, elevated={status.IsElevated}, profile={status.EffectiveProfileName}, foreground={status.ForegroundProcess}");
    Collect(200);

    Console.WriteLine("Remapping");
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("F13 -> F14 (source swallowed, target injected by engine)", "F14v F14^", Collect());

    Inject(Dn(0x7E), Up(0x7E));
    Check("F15 disabled", "", Collect());

    Inject(Dn(0x7F), Up(0x7F));
    Check("F16 -> Ctrl+Shift+F17", "LeftCtrlv LeftShiftv F17v F17^ LeftShift^ LeftCtrl^", Collect());

    Inject(Dn(0x81), Dn(0x82), Up(0x82), Up(0x81));
    Check("F18 as Ctrl, Ctrl+F19 -> F20 (layered, Ctrl released and restored)", "LeftCtrlv LeftCtrl^ F20v F20^ LeftCtrlv LeftCtrl^", Collect());

    Inject(Dn(0x84), Up(0x84));
    Check("F21 types \"ok\" via Unicode injection", "'o'v[m] 'o'^[m] 'k'v[m] 'k'^[m]", Collect(600));

    Inject(Dn(KeyCodes.LeftShift), Dn(0x85), Up(0x85), Up(KeyCodes.LeftShift));
    var macro = Collect(600);
    CheckTrue("Shift+F22 runs macro pressing F23", macro.Contains("F23v[m]") && macro.Contains("F23^[m]") && !macro.Any(e => e.StartsWith("F22")), string.Join(" ", macro));
    var shiftDowns = macro.Count(e => e.StartsWith("LeftShiftv"));
    var shiftUps = macro.Count(e => e.StartsWith("LeftShift^"));
    CheckTrue("Shift state balanced after macro", shiftDowns == shiftUps, string.Join(" ", macro));

    Inject(Dn(KeyCodes.LeftShift), Dn(0x84), Up(0x84), Up(KeyCodes.LeftShift));
    Collect();
    var launched = SpinWait.SpinUntil(() => File.Exists(launchMarker), 8000);
    CheckTrue("Shift+F21 launches a program (Launch action)", launched);

    var desktopMarker = Path.Combine(dir, "desktop-user.txt");
    var shellOk = ShellLauncher.TryShellExecuteAsDesktopUser("wscript.exe", $"//B //Nologo \"{markerScript}\" \"{desktopMarker}\"", dir, 0);
    CheckTrue("launch through the desktop shell (used when the engine is elevated) works", shellOk && SpinWait.SpinUntil(() => File.Exists(desktopMarker), 8000), $"(returned {shellOk})");

    Console.WriteLine("Latency");
    var samples = new List<double>();
    for (var i = 0; i < 40; i++)
    {
        var sw = Stopwatch.StartNew();
        InputInjector.SendKey(KeyCodes.F13, true, InputTags.TestHarness);
        while (sw.ElapsedMilliseconds < 500)
        {
            lock (gate) if (events.Contains("F14v")) break;
            Thread.SpinWait(200);
        }

        samples.Add(sw.Elapsed.TotalMilliseconds);
        InputInjector.SendKey(KeyCodes.F13, false, InputTags.TestHarness);
        Collect(20);
    }

    samples.Sort();
    Console.WriteLine($"          inject -> remapped output: median {samples[samples.Count / 2]:F2} ms, p95 {samples[(int)(samples.Count * 0.95)]:F2} ms");
    CheckTrue("median remap latency under 5 ms", samples[samples.Count / 2] < 5);

    Console.WriteLine("Application profiles and live reload");
    var fg = ProcessInfo.GetForegroundOwner()?.ProcessName;
    if (fg is null)
    {
        Console.WriteLine("  SKIP  no foreground window");
    }
    else
    {
        store.Update(d =>
        {
            var app = new Profile { Name = "AppSpecific", Applications = [fg], IncludeActiveProfile = true };
            app.KeyRemaps.Add(new KeyRemap { From = KeyCodes.F13, To = KeyChord.Parse("F24") });
            d.Profiles.Add(app);
        });
        var s = await WaitStatus(x => x.EffectiveProfileName == "AppSpecific");
        CheckTrue($"settings change picked up and app profile applied for {fg}", s?.EffectiveProfileName == "AppSpecific", $"(effective: {s?.EffectiveProfileName}, fg: {s?.ForegroundProcess})");
        Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
        Check("app profile overrides F13 -> F24", "F24v F24^", Collect());
        Inject(Dn(0x7E), Up(0x7E));
        Check("active profile mappings still apply underneath (F15 disabled)", "", Collect());
        store.Update(d => d.Profiles.RemoveAll(p => p.Name == "AppSpecific"));
        await WaitStatus(x => x.EffectiveProfileName == "E2E");
    }

    Console.WriteLine("Safety");
    Inject(Dn(KeyCodes.LeftShift), Dn(KeyCodes.RightShift), Dn(KeyCodes.Escape), Up(KeyCodes.Escape), Up(KeyCodes.RightShift), Up(KeyCodes.LeftShift));
    Collect();
    var paused = await WaitStatus(x => x.Paused);
    CheckTrue("Left Shift + Right Shift + Esc pauses remapping", paused?.Paused == true);
    var persisted = await WaitStatus(x => !x.RemappingEnabled);
    CheckTrue("emergency pause is persisted to settings", persisted?.RemappingEnabled == false && !store.Load().Document.RemappingEnabled);
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("while paused, keys pass through unchanged", "F13v[t] F13^[t]", Collect());

    store.Update(d => d.RemappingEnabled = true);
    var resumed = await WaitStatus(x => !x.Paused);
    CheckTrue("resuming via settings re-enables remapping", resumed?.Paused == false);
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("remapping works again after resume", "F14v F14^", Collect());

    // Emergency stop in a different order: Esc first, then both Shifts.
    Inject(Dn(KeyCodes.Escape), Dn(KeyCodes.LeftShift), Dn(KeyCodes.RightShift), Up(KeyCodes.RightShift), Up(KeyCodes.LeftShift), Up(KeyCodes.Escape));
    Collect();
    var paused2 = await WaitStatus(x => x.Paused);
    CheckTrue("emergency stop works when Esc is pressed first", paused2?.Paused == true);
    store.Update(d => d.RemappingEnabled = true);
    await WaitStatus(x => !x.Paused);
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("remapping works again after the second resume", "F14v F14^", Collect());

    await EngineClient.SendAsync(pipe, EngineCommands.ReinstallHook);
    Thread.Sleep(300);
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("remapping survives a hook re-install", "F14v F14^", Collect());

    var corrupt = File.ReadAllText(store.FilePath);
    File.WriteAllText(store.FilePath, "{ broken json");
    Thread.Sleep(800);
    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("corrupt settings file: engine falls back to last good settings", "F14v F14^", Collect());
    var afterCorrupt = await EngineClient.GetStatusAsync(pipe);
    CheckTrue("engine reports the settings recovery", afterCorrupt?.SettingsMessage?.Contains("restored") == true, afterCorrupt?.SettingsMessage ?? "(none)");
    File.WriteAllText(store.FilePath, corrupt);
    Thread.Sleep(500);

    // Hold F18 (= Left Ctrl) and shut the engine down: it must release the Ctrl it injected.
    Inject(Dn(0x81));
    Collect(200);
    await EngineClient.SendAsync(pipe, EngineCommands.Shutdown);
    var exited = engine.WaitForExit(5000);
    CheckTrue("engine exits on request", exited);
    Check("engine releases injected Ctrl on shutdown", "LeftCtrl^", Collect(300));
    Inject(Up(0x81));
    Collect(200);

    Inject(Dn(KeyCodes.F13), Up(KeyCodes.F13));
    Check("with the engine stopped, keys are untouched", "F13v[t] F13^[t]", Collect());
}
finally
{
    if (engine is { HasExited: false })
    {
        engine.Kill();
        engine.WaitForExit(2000);
    }

    recorder.Dispose();
    try { Directory.Delete(dir, true); } catch (IOException) { }
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {passes} CHECKS PASSED" : $"{failures} FAILED, {passes} passed");
return failures == 0 ? 0 : 1;
