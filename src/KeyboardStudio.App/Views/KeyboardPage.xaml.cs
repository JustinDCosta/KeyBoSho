using System.Windows;
using System.Windows.Controls;
using KeyboardStudio.App.ViewModels;
using KeyboardStudio.Platform.Hooks;
using KeyboardStudio.Platform.Input;

namespace KeyboardStudio.App.Views;

/// <summary>
/// Visual keyboard. While the page is visible and the window is active, a passive low-level hook
/// (installed after the engine's, so it sees physical keys before remapping) lights up pressed
/// keys and selects them. It never swallows input.
/// </summary>
public partial class KeyboardPage : UserControl
{
    private KeyboardHookThread? _hook;
    private Window? _window;

    public KeyboardPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
        SizeChanged += (_, _) => UpdateLayoutMode();
    }

    private KeyboardPageViewModel? Vm => DataContext as KeyboardPageViewModel;

    private void Attach()
    {
        _window = Window.GetWindow(this);
        if (_window is null || App.IsRenderMode) return;
        _window.Activated += OnActivated;
        _window.Deactivated += OnDeactivated;
        if (_window.IsActive) StartHook();
    }

    private void Detach()
    {
        if (_window is not null)
        {
            _window.Activated -= OnActivated;
            _window.Deactivated -= OnDeactivated;
        }

        StopHook();
    }

    private void OnActivated(object? sender, EventArgs e) => StartHook();

    private void OnDeactivated(object? sender, EventArgs e)
    {
        StopHook();
        Vm?.ClearPressed();
    }

    private void StartHook()
    {
        if (_hook is not null) return;
        try
        {
            _hook = new KeyboardHookThread("KeyboardStudio.KeyFinder", OnKey);
            _hook.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            _hook?.Dispose();
            _hook = null;
        }
    }

    private void StopHook()
    {
        _hook?.Dispose();
        _hook = null;
    }

    private bool OnKey(in KeyboardEvent e)
    {
        if (InputTags.IsOurs(e.ExtraInfo) || e.IsAltGrControl) return false;
        var code = e.Key;
        var down = e.Down;
        Dispatcher.BeginInvoke(() =>
        {
            // Do not steal selection while a dialog (e.g. key recording) is open.
            var select = !AppServices.Dialogs.IsOpen && _window?.IsActive == true;
            Vm?.OnPhysicalKey(code, down, select);
        });
        return false;
    }

    private void UpdateLayoutMode()
    {
        var stacked = ActualWidth < 1180;
        if (stacked)
        {
            DetailsColumn.Width = new GridLength(0);
            DetailsRow.Height = GridLength.Auto;
            Grid.SetColumn(DetailsCard, 0);
            Grid.SetRow(DetailsCard, 1);
            DetailsCard.Margin = new Thickness(0, 16, 0, 0);

            // Wide card: key actions on the left, its shortcuts on the right.
            SelectedLeft.Width = new GridLength(340);
            SelectedRight.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(ShortcutsSection, 0);
            Grid.SetColumn(ShortcutsSection, 1);
            ShortcutsSection.Margin = new Thickness(40, 0, 0, 0);
            ShortcutsDivider.Visibility = Visibility.Collapsed;
        }
        else
        {
            DetailsColumn.Width = new GridLength(316);
            DetailsRow.Height = new GridLength(0);
            Grid.SetColumn(DetailsCard, 1);
            Grid.SetRow(DetailsCard, 0);
            DetailsCard.Margin = new Thickness(16, 0, 0, 0);

            SelectedLeft.Width = new GridLength(1, GridUnitType.Star);
            SelectedRight.Width = new GridLength(0);
            Grid.SetRow(ShortcutsSection, 1);
            Grid.SetColumn(ShortcutsSection, 0);
            ShortcutsSection.Margin = new Thickness(0);
            ShortcutsDivider.Visibility = Visibility.Visible;
        }
    }
}
