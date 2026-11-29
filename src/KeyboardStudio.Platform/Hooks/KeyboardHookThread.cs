using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using KeyboardStudio.Core.Keys;
using static KeyboardStudio.Platform.Native.NativeMethods;

namespace KeyboardStudio.Platform.Hooks;

/// <summary>A key event as reported by the low-level keyboard hook.</summary>
public readonly struct KeyboardEvent
{
    public ushort VirtualKey { get; init; }
    public ushort ScanCode { get; init; }
    public bool Extended { get; init; }
    public bool Down { get; init; }
    public bool Injected { get; init; }
    public nuint ExtraInfo { get; init; }
    public uint Time { get; init; }

    /// <summary>Key code in Keyboard Studio space (numpad Enter is distinguished from Enter).</summary>
    public ushort Key => VirtualKey == KeyCodes.Enter && Extended ? KeyCodes.NumpadEnter : VirtualKey;

    /// <summary>The fake Left Ctrl Windows generates for AltGr on some layouts.</summary>
    public bool IsAltGrControl => VirtualKey == KeyCodes.LeftCtrl && ScanCode == 0x21D;
}

/// <summary>Return true to swallow the event.</summary>
public delegate bool KeyboardEventHandler(in KeyboardEvent e);

/// <summary>
/// Owns a dedicated, high-priority thread that installs a WH_KEYBOARD_LL hook and pumps Win32
/// messages for it. Low-level hooks are called on the installing thread, so keeping this thread
/// free of other work keeps the callback fast; Windows silently removes hooks that time out.
/// Work items can be marshalled onto the thread with <see cref="Post"/>, which lets all key state
/// live on one thread without locks.
/// </summary>
public sealed unsafe class KeyboardHookThread : IDisposable
{
    private const uint WM_INVOKE = WM_APP + 1;

    private readonly KeyboardEventHandler _handler;
    private readonly string _name;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly LowLevelKeyboardProc _proc; // rooted for the lifetime of the hook
    private Thread? _thread;
    private nint _hook;
    private uint _nativeThreadId;
    private int _managedThreadId;
    private long _lastEventTick;
    private Exception? _startError;
    private volatile bool _disposed;

    public KeyboardHookThread(string name, KeyboardEventHandler handler)
    {
        _name = name;
        _handler = handler;
        _proc = HookProc;
    }

    /// <summary>Raised on a thread-pool thread when the handler throws. The event is passed through.</summary>
    public event Action<Exception>? HandlerError;

    public bool IsInstalled => _hook != 0;

    public long LastEventTick => Interlocked.Read(ref _lastEventTick);

    public int ReinstallCount { get; private set; }

    public bool IsOnHookThread => Environment.CurrentManagedThreadId == _managedThreadId;

    public void Start(TimeSpan? timeout = null)
    {
        if (_thread is not null) throw new InvalidOperationException("Already started.");
        _thread = new Thread(Run)
        {
            Name = _name,
            IsBackground = true,
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
        if (!_ready.Wait(timeout ?? TimeSpan.FromSeconds(5)))
            throw new TimeoutException("The keyboard hook thread did not start in time.");
        if (_startError is not null) throw new InvalidOperationException("Could not install the keyboard hook.", _startError);
    }

    /// <summary>Runs <paramref name="action"/> on the hook thread.</summary>
    public void Post(Action action)
    {
        if (_disposed) return;
        _queue.Enqueue(action);
        if (_nativeThreadId != 0) PostThreadMessageW(_nativeThreadId, WM_INVOKE, 0, 0);
    }

    /// <summary>Removes and re-installs the hook. Must be called on the hook thread.</summary>
    public void Reinstall()
    {
        if (!IsOnHookThread) throw new InvalidOperationException("Reinstall must run on the hook thread.");
        Uninstall();
        Install();
        ReinstallCount++;
    }

    private void Run()
    {
        _managedThreadId = Environment.CurrentManagedThreadId;
        _nativeThreadId = GetCurrentThreadId();
        PeekMessageW(out _, 0, 0, 0, PM_NOREMOVE); // force creation of the message queue

        try
        {
            Install();
        }
        catch (Exception ex)
        {
            _startError = ex;
            _ready.Set();
            return;
        }

        _ready.Set();
        Interlocked.Exchange(ref _lastEventTick, Environment.TickCount64);

        while (true)
        {
            var r = GetMessageW(out var msg, 0, 0, 0);
            if (r == 0 || r == -1) break;
            if (msg.hwnd == 0 && msg.message == WM_INVOKE)
            {
                Drain();
                continue;
            }

            TranslateMessage(in msg);
            DispatchMessageW(in msg);
        }

        Drain();
        Uninstall();
    }

    private void Drain()
    {
        while (_queue.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }
    }

    private void Install()
    {
        _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _proc, GetModuleHandleW(null), 0);
        if (_hook == 0) throw new Win32Exception();
    }

    private void Uninstall()
    {
        if (_hook == 0) return;
        UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private nint HookProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode == HC_ACTION)
        {
            ref readonly var data = ref Unsafe.AsRef<KBDLLHOOKSTRUCT>((void*)lParam);
            var message = (int)wParam;
            var e = new KeyboardEvent
            {
                VirtualKey = (ushort)data.vkCode,
                ScanCode = (ushort)data.scanCode,
                Extended = (data.flags & LLKHF_EXTENDED) != 0,
                Down = message is WM_KEYDOWN or WM_SYSKEYDOWN,
                Injected = (data.flags & LLKHF_INJECTED) != 0,
                ExtraInfo = data.dwExtraInfo,
                Time = data.time,
            };
            Interlocked.Exchange(ref _lastEventTick, Environment.TickCount64);

            try
            {
                if (_handler(in e)) return 1;
            }
            catch (Exception ex)
            {
                // Never let an exception cross the native boundary; pass the key through instead.
                RaiseError(ex);
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void RaiseError(Exception ex)
    {
        var handler = HandlerError;
        if (handler is not null) ThreadPool.QueueUserWorkItem(_ => handler(ex));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_nativeThreadId != 0) PostThreadMessageW(_nativeThreadId, WM_QUIT, 0, 0);
        if (_thread is not null && Environment.CurrentManagedThreadId != _managedThreadId)
            _thread.Join(TimeSpan.FromSeconds(3));
        _ready.Dispose();
    }
}
