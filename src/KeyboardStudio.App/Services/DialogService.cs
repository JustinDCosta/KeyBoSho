using KeyboardStudio.App.Infrastructure;

namespace KeyboardStudio.App.Services;

/// <summary>Base for content shown in the in-window dialog overlay.</summary>
public class DialogViewModel : ObservableObject
{
    private string _title = "";
    private string? _message;
    private string _primaryText = "Save";
    private string? _secondaryText = "Cancel";
    private bool _isDestructive;
    private bool _canAccept = true;
    internal TaskCompletionSource<bool>? Completion;

    public string Title { get => _title; set => Set(ref _title, value); }

    public string? Message { get => _message; set => Set(ref _message, value); }

    public string PrimaryText { get => _primaryText; set => Set(ref _primaryText, value); }

    public string? SecondaryText { get => _secondaryText; set => Set(ref _secondaryText, value); }

    public bool IsDestructive { get => _isDestructive; set => Set(ref _isDestructive, value); }

    public bool CanAccept
    {
        get => _canAccept;
        protected set
        {
            if (Set(ref _canAccept, value)) System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Optional custom content (a view model with a matching DataTemplate).</summary>
    public virtual object? Body => null;

    public double Width { get; init; } = 440;

    /// <summary>Called before closing with "accept"; return false to keep the dialog open.</summary>
    public virtual bool OnAccepting() => true;

    public virtual void OnClosed(bool accepted)
    {
    }
}

public sealed class PromptDialogViewModel : DialogViewModel
{
    private string _text = "";

    public string Label { get; init; } = "";

    public string Text
    {
        get => _text;
        set
        {
            Set(ref _text, value);
            CanAccept = !string.IsNullOrWhiteSpace(value);
        }
    }
}

/// <summary>Shows one dialog at a time inside the main window (like a WinUI ContentDialog).</summary>
public sealed class DialogService : ObservableObject
{
    private DialogViewModel? _current;

    public DialogViewModel? Current
    {
        get => _current;
        private set
        {
            Set(ref _current, value);
            OnPropertyChanged(nameof(IsOpen));
        }
    }

    public bool IsOpen => _current is not null;

    public DialogService()
    {
        AcceptCommand = new RelayCommand(() => Close(true), () => _current?.CanAccept == true);
        CancelCommand = new RelayCommand(() => Close(false));
    }

    public RelayCommand AcceptCommand { get; }

    public RelayCommand CancelCommand { get; }

    public async Task<bool> ShowAsync(DialogViewModel dialog)
    {
        while (_current?.Completion is { } pending) await pending.Task; // queue behind an open dialog
        dialog.Completion = new TaskCompletionSource<bool>();
        Current = dialog;
        var result = await dialog.Completion.Task;
        return result;
    }

    public Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive = false, string? secondary = "Cancel") =>
        ShowAsync(new DialogViewModel { Title = title, Message = message, PrimaryText = primary, SecondaryText = secondary, IsDestructive = destructive });

    public Task AlertAsync(string title, string message) =>
        ShowAsync(new DialogViewModel { Title = title, Message = message, PrimaryText = "OK", SecondaryText = null });

    public async Task<string?> PromptAsync(string title, string label, string initial, string primary = "Save")
    {
        var vm = new PromptDialogViewModel { Title = title, Label = label, PrimaryText = primary, Text = initial };
        return await ShowAsync(vm) ? vm.Text.Trim() : null;
    }

    public void Close(bool accepted)
    {
        var dialog = _current;
        if (dialog is null) return;
        if (accepted && (!dialog.CanAccept || !dialog.OnAccepting())) return;
        Current = null;
        dialog.OnClosed(accepted);
        dialog.Completion?.TrySetResult(accepted);
    }
}
