using System.Collections.Concurrent;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Core.Remapping;
using KeyboardStudio.Platform.Input;
using KeyboardStudio.Platform.OS;

namespace KeyboardStudio.Engine;

/// <summary>
/// Executes slow actions (macros, typed text, launching programs) on a dedicated worker thread so
/// the keyboard hook callback never waits for them.
/// </summary>
internal sealed class ActionRunner : IDisposable
{
    private readonly BlockingCollection<(ShortcutRule Rule, int Token)> _queue = new(boundedCapacity: 32);
    private readonly Action<int> _completed;
    private readonly FileLog _log;
    private readonly Thread _thread;
    private CancellationTokenSource _cancel = new();

    public ActionRunner(Action<int> completed, FileLog log)
    {
        _completed = completed;
        _log = log;
        _thread = new Thread(Run) { Name = "KeyboardStudio.Actions", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Enqueue(ShortcutRule rule, int token)
    {
        if (_queue.IsAddingCompleted || !_queue.TryAdd((rule, token)))
        {
            _log.Warn("Action queue is full; an action was skipped.");
            if (token != 0) _completed(token);
        }
    }

    /// <summary>Stops the running macro (used when remapping is paused).</summary>
    public void CancelAll()
    {
        var old = Interlocked.Exchange(ref _cancel, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
    }

    private void Run()
    {
        foreach (var (rule, token) in _queue.GetConsumingEnumerable())
        {
            var cancel = _cancel.Token;
            try
            {
                Execute(rule.Action, cancel);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                _log.Error($"Action for {rule.Trigger.ToId()} failed", ex);
            }
            finally
            {
                if (token != 0) _completed(token);
            }
        }
    }

    private static void Execute(RuleAction action, CancellationToken cancel)
    {
        switch (action.Kind)
        {
            case ActionKind.Launch:
                ShellLauncher.Launch(action.Target!, action.Arguments);
                break;
            case ActionKind.TypeText:
                InputInjector.SendText(action.Text ?? string.Empty, InputTags.Macro, cancel);
                break;
            case ActionKind.Macro:
                RunMacro(action.Steps, cancel);
                break;
        }
    }

    private static void RunMacro(IReadOnlyList<MacroStep> steps, CancellationToken cancel)
    {
        var held = new List<ushort>();
        var buffer = new List<KeyStroke>(8);
        try
        {
            foreach (var step in steps)
            {
                if (cancel.IsCancellationRequested) break;
                var chord = step.Keys is null ? null : CompiledProfile.NormalizeOutput(step.Keys);
                switch (step.Kind)
                {
                    case MacroStepKind.Press when chord is not null:
                        buffer.Clear();
                        foreach (var k in chord.AllKeys.Select(Modifiers.ToPressable)) buffer.Add(new KeyStroke(k, true));
                        foreach (var k in chord.AllKeys.Select(Modifiers.ToPressable).Reverse()) buffer.Add(new KeyStroke(k, false));
                        InputInjector.Send(buffer.ToArray(), InputTags.Macro);
                        break;

                    case MacroStepKind.Hold when chord is not null:
                        buffer.Clear();
                        foreach (var k in chord.AllKeys.Select(Modifiers.ToPressable))
                        {
                            if (held.Contains(k)) continue;
                            buffer.Add(new KeyStroke(k, true));
                            held.Add(k);
                        }

                        InputInjector.Send(buffer.ToArray(), InputTags.Macro);
                        break;

                    case MacroStepKind.Release when chord is not null:
                        buffer.Clear();
                        foreach (var k in chord.AllKeys.Select(Modifiers.ToPressable).Reverse())
                        {
                            if (!held.Remove(k)) continue;
                            buffer.Add(new KeyStroke(k, false));
                        }

                        InputInjector.Send(buffer.ToArray(), InputTags.Macro);
                        break;

                    case MacroStepKind.Text:
                        InputInjector.SendText(step.Text ?? string.Empty, InputTags.Macro, cancel);
                        break;

                    case MacroStepKind.Delay:
                        cancel.WaitHandle.WaitOne(Math.Clamp(step.DelayMs, 1, 60_000));
                        break;
                }
            }
        }
        finally
        {
            // Never leave a key held down by a macro.
            for (var i = held.Count - 1; i >= 0; i--) InputInjector.SendKey(held[i], false, InputTags.Macro);
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        CancelAll();
        _thread.Join(TimeSpan.FromSeconds(2));
    }
}
