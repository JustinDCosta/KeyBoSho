using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using KeyboardStudio.App.Services;
using KeyboardStudio.App.ViewModels;
using KeyboardStudio.Core.Keys;

namespace KeyboardStudio.App.Controls;

public sealed record KeyOption(ushort Code, string Display, string Group)
{
    public override string ToString() => Display;
}

/// <summary>
/// Edits a key or key combination: record it by pressing the keys, or pick modifiers and a key
/// from the list (keyboard and screen-reader friendly).
/// </summary>
public partial class KeyInput : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(KeyChord), typeof(KeyInput),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((KeyInput)d).Sync()));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(CaptureMode), typeof(KeyInput), new PropertyMetadata(CaptureMode.Chord, (d, _) => ((KeyInput)d).Sync()));

    private static readonly Lazy<List<KeyOption>> s_keyOptions = new(() => KeyCatalog.PhysicalKeys
        .Select(k => new KeyOption(k.Code, Display.KeyName(k.Code), KeyCatalog.CategoryName(k.Category)))
        .ToList());

    private bool _syncing;
    private CancellationTokenSource? _capture;

    public KeyInput()
    {
        _syncing = true;
        InitializeComponent();
        var view = new ListCollectionView(s_keyOptions.Value);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(KeyOption.Group)));
        KeyCombo.ItemsSource = view;
        KeyCombo.SelectedItem = null;
        _syncing = false;
        Unloaded += (_, _) => _capture?.Cancel();
        Sync();
    }

    public KeyChord? Value
    {
        get => (KeyChord?)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Key: a single key (modifiers are keys too). Chord: modifiers plus a key.</summary>
    public CaptureMode Mode
    {
        get => (CaptureMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    private void Sync()
    {
        if (!IsInitialized && Caps is null) return;
        _syncing = true;
        try
        {
            var value = Value;
            var caps = Display.Keycaps(value);
            Caps.ItemsSource = caps;
            Placeholder.Visibility = caps.Count == 0 && _capture is null ? Visibility.Visible : Visibility.Collapsed;
            ModifierPanel.Visibility = Mode == CaptureMode.Chord ? Visibility.Visible : Visibility.Collapsed;

            var families = value?.Modifiers.Select(Modifiers.Family).ToHashSet() ?? [];
            CtrlToggle.IsChecked = families.Contains(ModifierFamily.Ctrl);
            ShiftToggle.IsChecked = families.Contains(ModifierFamily.Shift);
            AltToggle.IsChecked = families.Contains(ModifierFamily.Alt);
            WinToggle.IsChecked = families.Contains(ModifierFamily.Win);
            KeyCombo.SelectedItem = value is null ? null : s_keyOptions.Value.FirstOrDefault(o => o.Code == value.Key);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnManualChanged(object sender, RoutedEventArgs e) => UpdateFromManual();

    private void OnKeyComboChanged(object sender, SelectionChangedEventArgs e) => UpdateFromManual();

    private void UpdateFromManual()
    {
        if (_syncing) return;
        if (KeyCombo.SelectedItem is not KeyOption option)
        {
            return;
        }

        if (Mode == CaptureMode.Key)
        {
            Value = KeyChord.Single(option.Code);
            return;
        }

        var mods = new List<ushort>();
        if (CtrlToggle.IsChecked == true) mods.Add(KeyCodes.Ctrl);
        if (ShiftToggle.IsChecked == true) mods.Add(KeyCodes.Shift);
        if (AltToggle.IsChecked == true) mods.Add(KeyCodes.Alt);
        if (WinToggle.IsChecked == true) mods.Add(KeyCodes.Win);
        Value = new KeyChord(option.Code, mods);
    }

    private async void OnRecordClick(object sender, RoutedEventArgs e)
    {
        if (_capture is not null)
        {
            _capture.Cancel();
            return;
        }

        var window = Window.GetWindow(this);
        _capture = new CancellationTokenSource();
        void Deactivated(object? s, EventArgs a) => _capture?.Cancel();
        if (window is not null) window.Deactivated += Deactivated;

        RecordLabel.Text = "Cancel";
        RecordIcon.Text = "";
        RecordingText.Text = Mode == CaptureMode.Key ? "Press a key…" : "Press a key combination…";
        RecordingText.Visibility = Visibility.Visible;
        Caps.Visibility = Visibility.Collapsed;
        Placeholder.Visibility = Visibility.Collapsed;
        ValueBox.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentFillColorDefaultBrush");

        try
        {
            var result = await AppServices.Capture.CaptureAsync(Mode, held =>
            {
                if (held.Count > 0) RecordingText.Text = string.Join(" + ", held.Select(Display.KeyLabel)) + " …";
            }, _capture.Token);
            if (result is not null) Value = result;
        }
        finally
        {
            if (window is not null) window.Deactivated -= Deactivated;
            _capture.Dispose();
            _capture = null;
            RecordLabel.Text = "Record";
            RecordIcon.Text = "";
            RecordingText.Visibility = Visibility.Collapsed;
            Caps.Visibility = Visibility.Visible;
            ValueBox.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            Sync();
            RecordButton.Focus();
        }
    }
}
