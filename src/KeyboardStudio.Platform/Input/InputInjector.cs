using System.Buffers;
using System.Runtime.InteropServices;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Remapping;
using static KeyboardStudio.Platform.Native.NativeMethods;

namespace KeyboardStudio.Platform.Input;

/// <summary>dwExtraInfo values that mark input injected by Keyboard Studio.</summary>
public static class InputTags
{
    /// <summary>Remaps and shortcut output sent from the hook thread.</summary>
    public const nuint Engine = 0x4B53_0101;

    /// <summary>Output of macros and typed text sent from the action worker.</summary>
    public const nuint Macro = 0x4B53_0103;

    /// <summary>Watchdog probe; swallowed by the engine's own hook.</summary>
    public const nuint Heartbeat = 0x4B53_0105;

    /// <summary>Used by the end-to-end test harness to simulate physical input.</summary>
    public const nuint TestHarness = 0x7E57_0001;

    public static bool IsOurs(nuint extraInfo) => (extraInfo & unchecked((nuint)0xFFFF_FF00)) == 0x4B53_0100;
}

/// <summary>
/// Injects keyboard input with SendInput, supplying the scan code and extended-key flag that
/// match the virtual key so applications that read scan codes (terminals, games) behave as if a
/// real key had been pressed.
/// </summary>
public static unsafe class InputInjector
{
    private const int MaxBatch = 256;

    public static uint Send(ReadOnlySpan<KeyStroke> strokes, nuint tag)
    {
        if (strokes.IsEmpty) return 0;
        var hkl = ForegroundLayout();
        var count = Math.Min(strokes.Length, MaxBatch);
        var inputs = stackalloc INPUT[count];
        for (var i = 0; i < count; i++) Fill(ref inputs[i], strokes[i].Key, strokes[i].Down, tag, hkl);
        return SendInput((uint)count, inputs, sizeof(INPUT));
    }

    public static uint SendKey(ushort key, bool down, nuint tag)
    {
        Span<KeyStroke> one = [new KeyStroke(key, down)];
        return Send(one, tag);
    }

    /// <summary>Types text using Unicode packets; newlines and tabs are sent as Enter and Tab.</summary>
    public static int SendText(string text, nuint tag, CancellationToken cancel = default)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var hkl = ForegroundLayout();
        var pool = ArrayPool<INPUT>.Shared;
        var buffer = pool.Rent(MaxBatch);
        var n = 0;
        var sent = 0;
        try
        {
            void Flush()
            {
                if (n == 0) return;
                fixed (INPUT* p = buffer) sent += (int)SendInput((uint)n, p, sizeof(INPUT));
                n = 0;
                Thread.Sleep(1); // give slow applications a chance to drain their queues
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (cancel.IsCancellationRequested) break;
                if (n > MaxBatch - 4) Flush();
                var c = text[i];
                if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') continue;
                    c = '\n';
                }

                if (c is '\n' or '\t')
                {
                    var vk = c == '\n' ? KeyCodes.Enter : KeyCodes.Tab;
                    Fill(ref buffer[n++], vk, true, tag, hkl);
                    Fill(ref buffer[n++], vk, false, tag, hkl);
                    continue;
                }

                FillUnicode(ref buffer[n++], c, true, tag);
                FillUnicode(ref buffer[n++], c, false, tag);
            }

            Flush();
        }
        finally
        {
            pool.Return(buffer);
        }

        return sent;
    }

    private static nint ForegroundLayout()
    {
        var hwnd = GetForegroundWindow();
        var thread = hwnd != 0 ? GetWindowThreadProcessId(hwnd, out _) : 0;
        return GetKeyboardLayout(thread);
    }

    private static void FillUnicode(ref INPUT input, char c, bool down, nuint tag)
    {
        input = default;
        input.type = INPUT_KEYBOARD;
        input.U.ki.wVk = 0;
        input.U.ki.wScan = c;
        input.U.ki.dwFlags = KEYEVENTF_UNICODE | (down ? 0 : KEYEVENTF_KEYUP);
        input.U.ki.dwExtraInfo = tag;
    }

    private static void Fill(ref INPUT input, ushort key, bool down, nuint tag, nint hkl)
    {
        var (vk, scan, extended) = Describe(key, hkl);
        input = default;
        input.type = INPUT_KEYBOARD;
        input.U.ki.wVk = vk;
        input.U.ki.wScan = scan;
        input.U.ki.dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
        input.U.ki.dwExtraInfo = tag;
    }

    /// <summary>Maps a Keyboard Studio key code to (virtual key, scan code, extended flag).</summary>
    public static (ushort Vk, ushort Scan, bool Extended) Describe(ushort key, nint hkl)
    {
        switch (key)
        {
            case KeyCodes.NumpadEnter: return (KeyCodes.Enter, 0x1C, true);
            case KeyCodes.MaskKey: return (KeyCodes.MaskKey, 0, false);
            case KeyCodes.Pause: return (KeyCodes.Pause, 0x45, false);
            case KeyCodes.NumLock: return (KeyCodes.NumLock, 0x45, true);
            case KeyCodes.Win: key = KeyCodes.LeftWin; break;
            case KeyCodes.Ctrl: key = KeyCodes.LeftCtrl; break;
            case KeyCodes.Shift: key = KeyCodes.LeftShift; break;
            case KeyCodes.Alt: key = KeyCodes.LeftAlt; break;
        }

        var vk = (ushort)(key & 0xFF);
        var sc = MapVirtualKeyExW(vk, MAPVK_VK_TO_VSC_EX, hkl);
        var prefix = sc & 0xFF00;
        var extended = prefix is 0xE000 or 0xE100 || IsExtendedVirtualKey(vk);
        return (vk, (ushort)(sc & 0xFF), extended);
    }

    private static bool IsExtendedVirtualKey(ushort vk) => vk switch
    {
        KeyCodes.RightCtrl or KeyCodes.RightAlt or KeyCodes.LeftWin or KeyCodes.RightWin or KeyCodes.Apps => true,
        KeyCodes.Insert or KeyCodes.Delete or KeyCodes.Home or KeyCodes.End or KeyCodes.PageUp or KeyCodes.PageDown => true,
        KeyCodes.Left or KeyCodes.Up or KeyCodes.Right or KeyCodes.Down => true,
        KeyCodes.Divide or KeyCodes.PrintScreen or KeyCodes.Cancel or KeyCodes.Sleep => true,
        >= KeyCodes.BrowserBack and <= KeyCodes.LaunchApp2 => true,
        _ => false,
    };

    /// <summary>True when Windows currently reports the key as down (async key state).</summary>
    public static bool IsKeyDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Milliseconds since the last keyboard or mouse input in this session.</summary>
    public static long MillisecondsSinceLastInput()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return long.MaxValue;
        return (uint)Environment.TickCount - info.dwTime;
    }
}
