using System.Windows.Threading;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Platform.Hooks;
using KeyboardStudio.Platform.Input;

namespace KeyboardStudio.App.Services;

public enum CaptureMode
{
    /// <summary>The first key pressed.</summary>
    Key,

    /// <summary>Modifiers held plus the first non-modifier key.</summary>
    Chord,
}

/// <summary>
/// Records the next physical key or key combination. The app installs its own low-level hook for
/// the duration of the capture; because it is installed after the engine's hook, it sees keys
/// before any remapping, and it swallows them so shortcuts like Win or Alt+F4 do not trigger.
/// Capture always ends: on completion, cancellation, or after a timeout.
/// </summary>
public sealed class KeyCaptureService
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public bool IsCapturing { get; private set; }

    public async Task<KeyChord?> CaptureAsync(CaptureMode mode, Action<IReadOnlyList<ushort>>? progress, CancellationToken cancel)
    {
        if (IsCapturing) return null;
        IsCapturing = true;
        var completion = new TaskCompletionSource<KeyChord?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new List<ushort>();
        var pressed = new List<ushort>();
        KeyChord? result = null;

        KeyboardHookThread? hook = null;
        hook = new KeyboardHookThread("KeyboardStudio.Capture", (in KeyboardEvent e) =>
        {
            if (InputTags.IsOurs(e.ExtraInfo)) return false;
            if (e.IsAltGrControl) return true;
            var key = e.Key;
            if (key is KeyCodes.None or KeyCodes.MaskKey or KeyCodes.Packet) return true;

            if (e.Down)
            {
                if (!held.Contains(key)) held.Add(key);
                if (!pressed.Contains(key)) pressed.Add(key);
                if (result is null)
                {
                    if (mode == CaptureMode.Key)
                        result = KeyChord.Single(key);
                    else if (!Modifiers.IsModifier(key))
                        result = new KeyChord(key, held.Where(Modifiers.IsModifier).Select(m => Modifiers.GenericKey(Modifiers.Family(m))));
                }
            }
            else
            {
                held.Remove(key);
                if (held.Count == 0)
                {
                    if (result is null && mode == CaptureMode.Chord && pressed.Count > 0)
                    {
                        // Only modifiers were pressed: the last one is the main key (e.g. Ctrl+Shift).
                        var main = pressed[^1];
                        result = new KeyChord(main, pressed.Take(pressed.Count - 1).Select(m => Modifiers.GenericKey(Modifiers.Family(m))));
                    }

                    if (result is not null) completion.TrySetResult(result);
                }
            }

            var snapshot = held.ToArray();
            if (progress is not null) _dispatcher.BeginInvoke(() => progress(snapshot));
            return true;
        });

        try
        {
            hook.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Timeout);
            await using var _ = timeout.Token.Register(() => completion.TrySetResult(null));
            return await completion.Task;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        finally
        {
            hook.Dispose();
            IsCapturing = false;
        }
    }
}
