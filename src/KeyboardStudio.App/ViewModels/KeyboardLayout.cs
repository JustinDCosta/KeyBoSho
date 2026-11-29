using KeyboardStudio.App.Infrastructure;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Platform.Input;

namespace KeyboardStudio.App.ViewModels;

public enum KeyVisualState
{
    Normal,
    Remapped,
    Disabled,
}

/// <summary>One key on the visual keyboard.</summary>
public sealed class KeyItem : ObservableObject
{
    private string _label = "";
    private string? _mapping;
    private KeyVisualState _state;
    private bool _hasShortcut;
    private bool _isSelected;
    private bool _isPressed;
    private bool _hasWarning;
    private string _toolTip = "";

    public KeyItem(ushort code, double left, double top, double width, double height)
    {
        Code = code;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public ushort Code { get; }
    public double Left { get; }
    public double Top { get; }
    public double Width { get; }
    public double Height { get; }

    public string Label
    {
        get => _label;
        set
        {
            if (Set(ref _label, value)) OnPropertyChanged(nameof(LabelSize));
        }
    }

    public double LabelSize => _label.Length > 6 ? 11.5 : _label.Length > 3 ? 12.5 : _label.Length > 1 ? 14 : 18;

    public string? Mapping { get => _mapping; set { if (Set(ref _mapping, value)) OnPropertyChanged(nameof(AutomationName)); } }
    public KeyVisualState State { get => _state; set { if (Set(ref _state, value)) OnPropertyChanged(nameof(AutomationName)); } }
    public bool HasShortcut { get => _hasShortcut; set => Set(ref _hasShortcut, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool IsPressed { get => _isPressed; set => Set(ref _isPressed, value); }
    public bool HasWarning { get => _hasWarning; set => Set(ref _hasWarning, value); }
    public string ToolTip { get => _toolTip; set => Set(ref _toolTip, value); }

    public string AutomationName => State switch
    {
        KeyVisualState.Disabled => $"{Display.KeyName(Code)}, disabled",
        KeyVisualState.Remapped => $"{Display.KeyName(Code)}, remapped to {Mapping}",
        _ => Display.KeyName(Code),
    };
}

/// <summary>Full-size ANSI keyboard geometry. Character keys are defined by scan code so the
/// legends follow the user's keyboard layout (e.g. AZERTY).</summary>
public static class KeyboardLayout
{
    public const double Unit = 54;
    public const double Gap = 6;
    public const double WidthUnits = 22.5;
    public const double HeightUnits = 6.25;

    public static double PixelWidth => WidthUnits * Unit - Gap;
    public static double PixelHeight => HeightUnits * Unit - Gap;

    private readonly record struct Def(double X, double Y, double W, double H, ushort Scan, ushort Vk);

    public static List<KeyItem> Create()
    {
        var defs = new List<Def>(110);
        void Fixed(double x, double y, ushort vk, double w = 1, double h = 1) => defs.Add(new Def(x, y, w, h, 0, vk));
        void Scan(double x, double y, ushort scan, ushort usVk, double w = 1) => defs.Add(new Def(x, y, w, 1, scan, usVk));

        // Function row
        Fixed(0, 0, KeyCodes.Escape);
        for (var i = 0; i < 4; i++) Fixed(2 + i, 0, (ushort)(KeyCodes.F1 + i));
        for (var i = 0; i < 4; i++) Fixed(6.5 + i, 0, (ushort)(KeyCodes.F1 + 4 + i));
        for (var i = 0; i < 4; i++) Fixed(11 + i, 0, (ushort)(KeyCodes.F1 + 8 + i));
        Fixed(15.25, 0, KeyCodes.PrintScreen);
        Fixed(16.25, 0, KeyCodes.ScrollLock);
        Fixed(17.25, 0, KeyCodes.Pause);

        // Number row
        var y = 1.25;
        Scan(0, y, 0x29, KeyCodes.Oem3);
        for (var i = 0; i < 10; i++) Scan(1 + i, y, (ushort)(0x02 + i), (ushort)(i == 9 ? '0' : '1' + i));
        Scan(11, y, 0x0C, KeyCodes.OemMinus);
        Scan(12, y, 0x0D, KeyCodes.OemPlus);
        Fixed(13, y, KeyCodes.Backspace, 2);
        Fixed(15.25, y, KeyCodes.Insert);
        Fixed(16.25, y, KeyCodes.Home);
        Fixed(17.25, y, KeyCodes.PageUp);
        Fixed(18.5, y, KeyCodes.NumLock);
        Fixed(19.5, y, KeyCodes.Divide);
        Fixed(20.5, y, KeyCodes.Multiply);
        Fixed(21.5, y, KeyCodes.Subtract);

        // Top letter row
        y = 2.25;
        Fixed(0, y, KeyCodes.Tab, 1.5);
        const string top = "QWERTYUIOP";
        for (var i = 0; i < top.Length; i++) Scan(1.5 + i, y, (ushort)(0x10 + i), top[i]);
        Scan(11.5, y, 0x1A, KeyCodes.Oem4);
        Scan(12.5, y, 0x1B, KeyCodes.Oem6);
        Scan(13.5, y, 0x2B, KeyCodes.Oem5, 1.5);
        Fixed(15.25, y, KeyCodes.Delete);
        Fixed(16.25, y, KeyCodes.End);
        Fixed(17.25, y, KeyCodes.PageDown);
        Fixed(18.5, y, (ushort)(KeyCodes.Numpad0 + 7));
        Fixed(19.5, y, (ushort)(KeyCodes.Numpad0 + 8));
        Fixed(20.5, y, (ushort)(KeyCodes.Numpad0 + 9));
        Fixed(21.5, y, KeyCodes.Add, 1, 2);

        // Home row
        y = 3.25;
        Fixed(0, y, KeyCodes.CapsLock, 1.75);
        const string home = "ASDFGHJKL";
        for (var i = 0; i < home.Length; i++) Scan(1.75 + i, y, (ushort)(0x1E + i), home[i]);
        Scan(10.75, y, 0x27, KeyCodes.Oem1);
        Scan(11.75, y, 0x28, KeyCodes.Oem7);
        Fixed(12.75, y, KeyCodes.Enter, 2.25);
        Fixed(18.5, y, (ushort)(KeyCodes.Numpad0 + 4));
        Fixed(19.5, y, (ushort)(KeyCodes.Numpad0 + 5));
        Fixed(20.5, y, (ushort)(KeyCodes.Numpad0 + 6));

        // Bottom letter row
        y = 4.25;
        Fixed(0, y, KeyCodes.LeftShift, 2.25);
        const string bottom = "ZXCVBNM";
        ushort[] bottomScans = [0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32];
        for (var i = 0; i < bottom.Length; i++) Scan(2.25 + i, y, bottomScans[i], bottom[i]);
        Scan(9.25, y, 0x33, KeyCodes.OemComma);
        Scan(10.25, y, 0x34, KeyCodes.OemPeriod);
        Scan(11.25, y, 0x35, KeyCodes.Oem2);
        Fixed(12.25, y, KeyCodes.RightShift, 2.75);
        Fixed(16.25, y, KeyCodes.Up);
        Fixed(18.5, y, (ushort)(KeyCodes.Numpad0 + 1));
        Fixed(19.5, y, (ushort)(KeyCodes.Numpad0 + 2));
        Fixed(20.5, y, (ushort)(KeyCodes.Numpad0 + 3));
        Fixed(21.5, y, KeyCodes.NumpadEnter, 1, 2);

        // Space row
        y = 5.25;
        Fixed(0, y, KeyCodes.LeftCtrl, 1.25);
        Fixed(1.25, y, KeyCodes.LeftWin, 1.25);
        Fixed(2.5, y, KeyCodes.LeftAlt, 1.25);
        Fixed(3.75, y, KeyCodes.SpaceBar, 6.25);
        Fixed(10, y, KeyCodes.RightAlt, 1.25);
        Fixed(11.25, y, KeyCodes.RightWin, 1.25);
        Fixed(12.5, y, KeyCodes.Apps, 1.25);
        Fixed(13.75, y, KeyCodes.RightCtrl, 1.25);
        Fixed(15.25, y, KeyCodes.Left);
        Fixed(16.25, y, KeyCodes.Down);
        Fixed(17.25, y, KeyCodes.Right);
        Fixed(18.5, y, KeyCodes.Numpad0, 2);
        Fixed(20.5, y, KeyCodes.Decimal);

        var items = new List<KeyItem>(defs.Count);
        var used = new HashSet<ushort>();
        foreach (var d in defs)
        {
            var vk = d.Vk;
            if (d.Scan != 0)
            {
                var mapped = KeyboardLayoutInfo.VirtualKeyForScanCode(d.Scan, false);
                if (mapped != 0 && KeyCatalog.IsKnown(mapped) && !used.Contains(mapped)) vk = mapped;
            }

            if (!used.Add(vk)) continue;
            items.Add(new KeyItem(vk, d.X * Unit, d.Y * Unit, d.W * Unit - Gap, d.H * Unit - Gap));
        }

        return items;
    }

    /// <summary>Keycap legend shown on the visual keyboard.</summary>
    public static string Legend(ushort key) => key switch
    {
        KeyCodes.SpaceBar => "",
        KeyCodes.LeftWin or KeyCodes.RightWin => "Win",
        KeyCodes.LeftCtrl or KeyCodes.RightCtrl => "Ctrl",
        KeyCodes.LeftAlt or KeyCodes.RightAlt => "Alt",
        KeyCodes.LeftShift or KeyCodes.RightShift => "Shift",
        KeyCodes.NumpadEnter => "Enter",
        KeyCodes.Backspace => "Backspace",
        _ => KeyboardLayoutInfo.Label(key),
    };
}
