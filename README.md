# Keyboard Studio

A Windows keyboard customization app: remap keys, build shortcuts and macros, keep multiple
profiles (including per-app profiles), and see everything on an interactive keyboard.

## Features

- **Key remaps**: make a key act as another key, send a combination, or do nothing. Swaps work (remaps never chain).
- **Shortcuts**: exact-match combinations (or a bare key such as F9) that send keys, type text, run a macro,
  open an app/file/URL, switch profile, or pause remapping.
- **Macros**: press / hold / release / type text / wait steps; held keys are always released at the end.
- **Profiles**: quick switching from the app, the tray icon or a shortcut; per-app activation by executable name,
  optionally layered over the active profile; import/export as `*.kbprofile.json`.
- **Visual keyboard**: remapped, disabled and shortcut keys are marked; pressing a physical key highlights and selects it.
  Legends follow the current keyboard layout (keys are positioned by scan code).
- **Safety**: conflict detection, warnings plus explicit confirmation before an essential key (Esc, Enter, Backspace,
  Tab, Space, Ctrl, Shift, Alt) becomes unreachable, an emergency stop (**Left Shift + Right Shift + Esc**), a tray menu
  that works with the mouse only, automatic backups before reset/restore, and recovery from corrupt settings.

## Architecture

| Project | Role |
|---|---|
| `KeyboardStudio.Core` | Model, JSON storage (atomic writes, last-good backup), validation, and the remapping state machine (`RemapProcessor`): pure logic with no Win32, unit tested. |
| `KeyboardStudio.Platform` | Win32: low-level hook thread, `SendInput` with real scan codes, foreground/desktop-switch tracking, named-pipe IPC, startup registration, de-elevated launching. |
| `KeyboardStudio.Engine` | Background process (`KeyboardStudio.Engine.exe`) with a tray icon. Applies mappings system-wide. |
| `KeyboardStudio.App` | WPF (.NET 10, Fluent theme) settings app (`KeyboardStudio.exe`). Edits `%APPDATA%\KeyboardStudio\settings.json`; the engine reloads on change. |

### Why a low-level hook and not the Scancode Map registry value

| | `WH_KEYBOARD_LL` + `SendInput` (chosen; same approach as PowerToys Keyboard Manager and AutoHotkey) | `Scancode Map` (SharpKeys) |
|---|---|---|
| Mappings | Keys, combinations, macros, per-app | 1:1 keys only |
| Applying changes | Instant, no admin | Admin + reboot each time |
| Scope | Current user | All users, also sign-in screen |
| Reverting | Stop the engine and every key is normal again | Registry edit + reboot |
| Limits | Not on secure desktops (sign-in, lock, UAC); Ctrl+Alt+Del / Win+L can't be changed; admin windows need an elevated engine | Can't do combinations |

The engine is a per-user process rather than a Windows service because services run in session 0 and
cannot hook the interactive desktop. Hook reliability measures:

- A dedicated high-priority hook thread that does no allocation or I/O in the callback.
- Remap output is injected inside the callback (which keeps typing order); macros and launches run on a worker thread.
- The engine tags its own input (`dwExtraInfo`) so it never processes it again.
- The decision made on key-down is replayed on key-up, so switching profiles can't leave a key stuck down.
- Injected keys are released on pause, desktop switch and exit.
- A dummy key stops Windows treating a lone Win/Alt release as "open Start / the menu bar".
- A watchdog re-installs the hook if Windows silently removes it after timeouts.

## Build and run

Requires the .NET 10 SDK on Windows 10/11.

```powershell
git clone https://github.com/JustinDCosta/KeyBoSho.git
cd KeyBoSho
dotnet build KeyboardStudio.sln
.\src\KeyboardStudio.App\bin\Debug\net10.0-windows\KeyboardStudio.exe
```

The app starts the engine automatically. Turn on **Settings → Start with Windows** to have the engine start at sign-in.

## Tests

```powershell
dotnet test tests\KeyboardStudio.Core.Tests
.\tests\KeyboardStudio.E2E\bin\Debug\net10.0-windows\KeyboardStudio.E2E.exe        # real engine, OS-level
.\tests\KeyboardStudio.E2E\bin\Debug\net10.0-windows\KeyboardStudio.E2E.exe --ui   # real app via UI Automation
```

The end-to-end tests install a recorder hook *before* starting the engine. Windows calls low-level hooks
newest-first, so the recorder sees exactly what the engine lets through or injects. Test input uses F13–F24 and is
swallowed by the recorder so it never reaches the focused app. Each test run uses its own temporary settings folder.

## Verification status

Verified on Windows 11 (build 26300) by the automated suites: 37 unit tests, 27 engine checks and 29 UI checks.

- **Remaps:** key → key, key → combination, disabled keys, remapped modifiers inside shortcuts.
- **Shortcuts:** sending keys, Unicode text, macros, and Launch (including the de-elevated desktop-shell path).
- **Profiles:** per-app profiles layered over the active profile.
- **Settings:** live reload and corrupt-settings recovery.
- **Safety:** emergency stop in any key order (persisted), and injected keys released on shutdown.
- **Engine:** keeps running after the app closes, and leaves keys untouched once stopped.
- **App:** key recording (keys never leak to other apps), the sidebar on/off switch, reset with automatic backup and restore,
  Start with Windows (the Run key entry is added and removed), the visible window, and the key finder.

Implemented but not yet verified:

- Engine running as administrator and the elevated startup task (both need a UAC approval).
- Actual start-up at sign-in.
- Watchdog auto-detection of a silently removed hook (only manual re-install is tested).
- Key release on lock or UAC desktop switches.
- AltGr layouts and non-US keycap legends.
- Tray menu actions.
- Import/export through the file dialogs (the import/export logic itself is unit tested).
- The wide side-by-side keyboard layout.

## Limitations

- No remapping on the sign-in screen, lock screen or UAC prompts, and Ctrl+Alt+Del and Win+L can't be changed. Windows imposes these limits on every user-mode remapper.
- Apps running as administrator are covered only when **Run as administrator** is on (UAC prompt; at sign-in this uses a scheduled task with highest privileges).
- Some games with anti-cheat ignore injected input.
- The visual keyboard shows a full-size ANSI layout; other keys (e.g. ISO `<>`, F13–F24) can still be recorded or picked from the list.
