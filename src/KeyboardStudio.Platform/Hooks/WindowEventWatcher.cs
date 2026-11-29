using static KeyboardStudio.Platform.Native.NativeMethods;

namespace KeyboardStudio.Platform.Hooks;

/// <summary>
/// Watches foreground-window changes and desktop switches (UAC prompt, lock screen) with
/// out-of-context WinEvent hooks. Must be created and disposed on a thread that pumps messages
/// (the keyboard hook thread); callbacks are delivered on that thread.
/// </summary>
public sealed class WindowEventWatcher : IDisposable
{
    private readonly WinEventProc _proc; // rooted
    private readonly Action<nint> _onForeground;
    private readonly Action _onDesktopSwitch;
    private nint _foregroundHook;
    private nint _desktopHook;

    public WindowEventWatcher(Action<nint> onForeground, Action onDesktopSwitch)
    {
        _onForeground = onForeground;
        _onDesktopSwitch = onDesktopSwitch;
        _proc = Callback;
        _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _desktopHook = SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH, 0, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    public bool IsActive => _foregroundHook != 0;

    private void Callback(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (eventType == EVENT_SYSTEM_FOREGROUND) _onForeground(hwnd);
            else if (eventType == EVENT_SYSTEM_DESKTOPSWITCH) _onDesktopSwitch();
        }
        catch
        {
            // A failure to classify a window must never take the engine down.
        }
    }

    public void Dispose()
    {
        if (_foregroundHook != 0) UnhookWinEvent(_foregroundHook);
        if (_desktopHook != 0) UnhookWinEvent(_desktopHook);
        _foregroundHook = _desktopHook = 0;
    }
}
