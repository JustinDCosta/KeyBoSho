using System.IO;
using KeyboardStudio.Core.Keys;
using KeyboardStudio.Core.Model;
using KeyboardStudio.Platform.Input;

namespace KeyboardStudio.App.ViewModels;

/// <summary>Turns model values into short UI text.</summary>
public static class Display
{
    public static class Glyphs
    {
        public const string Keyboard = "";
        public const string Remap = "";
        public const string Shortcut = "";
        public const string Profiles = "";
        public const string Settings = "";
        public const string Add = "";
        public const string Delete = "";
        public const string Edit = "";
        public const string More = "";
        public const string Record = "";
        public const string Import = "";
        public const string Export = "";
        public const string Copy = "";
        public const string Rename = "";
        public const string Warning = "";
        public const string Info = "";
        public const string Shield = "";
        public const string Block = "";
        public const string Text = "";
        public const string Macro = "";
        public const string Open = "";
        public const string Pause = "";
        public const string Arrow = "";
        public const string Clock = "";
        public const string Up = "";
        public const string Down = "";
        public const string Folder = "";
        public const string Refresh = "";
        public const string Check = "";
        public const string Reset = "";
        public const string App = "";
        public const string Power = "";
    }

    /// <summary>Keycap legend in the current keyboard layout.</summary>
    public static string KeyLabel(ushort key)
    {
        if (Modifiers.IsSidedModifier(key)) return KeyCatalog.Get(key).DisplayName;
        return KeyboardLayoutInfo.Label(key);
    }

    /// <summary>Labels for each keycap of a combination.</summary>
    public static IReadOnlyList<string> Keycaps(KeyChord? chord) =>
        chord is null ? [] : chord.AllKeys.Select(KeyLabel).ToList();

    public static string ChordText(KeyChord? chord) =>
        chord is null ? "None" : string.Join(" + ", Keycaps(chord));

    /// <summary>Readable combination for sentences, e.g. "Ctrl + Down Arrow".</summary>
    public static string ChordName(KeyChord? chord) =>
        chord is null ? "None" : string.Join(" + ", chord.Modifiers.Select(KeyLabel).Append(KeyName(chord.Key)));

    public static string KeyName(ushort key)
    {
        var info = KeyCatalog.Get(key);
        if (info.Category is KeyCategory.Symbol or KeyCategory.Letter or KeyCategory.Digit)
        {
            var label = KeyboardLayoutInfo.Label(key);
            return info.Category == KeyCategory.Symbol && label != info.Label ? $"{label} ({info.DisplayName})" : info.Category == KeyCategory.Symbol ? info.DisplayName : label;
        }

        return info.DisplayName;
    }

    public static (string Glyph, string Text) DescribeAction(RuleAction action, SettingsDocument settings)
    {
        switch (action.Kind)
        {
            case ActionKind.SendKeys:
                return (Glyphs.Keyboard, action.Keys is null ? "Send keys (not set)" : $"Send {ChordName(action.Keys)}");
            case ActionKind.Disable:
                return (Glyphs.Block, "Block the shortcut");
            case ActionKind.TypeText:
                var text = (action.Text ?? "").ReplaceLineEndings(" ↵ ");
                if (text.Length > 48) text = text[..47] + "…";
                return (Glyphs.Text, $"Type “{text}”");
            case ActionKind.Macro:
                var n = action.Steps.Count;
                return (Glyphs.Macro, $"Run macro · {n} step{(n == 1 ? "" : "s")}");
            case ActionKind.Launch:
                var target = action.Target ?? "";
                string name;
                try
                {
                    name = Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile ? uri.Host : Path.GetFileName(target.TrimEnd('\\', '/'));
                }
                catch (ArgumentException)
                {
                    name = target;
                }

                return (Glyphs.Open, $"Open {(string.IsNullOrEmpty(name) ? target : name)}");
            case ActionKind.SwitchProfile:
                var p = action.ProfileId is Guid id ? settings.FindProfile(id) : null;
                return (Glyphs.Profiles, p is null ? "Switch profile (missing)" : $"Switch to “{p.Name}”");
            case ActionKind.ToggleRemapping:
                return (Glyphs.Pause, "Pause or resume remapping");
            default:
                return (Glyphs.Info, action.Kind.ToString());
        }
    }

    public static string ActionKindName(ActionKind kind) => kind switch
    {
        ActionKind.SendKeys => "Send a key or combination",
        ActionKind.TypeText => "Type text",
        ActionKind.Macro => "Run a macro",
        ActionKind.Launch => "Open an app, file or website",
        ActionKind.SwitchProfile => "Switch profile",
        ActionKind.ToggleRemapping => "Pause or resume remapping",
        ActionKind.Disable => "Do nothing (block the shortcut)",
        _ => kind.ToString(),
    };

    public static string Plural(int n, string singular, string? plural = null) => $"{n} {(n == 1 ? singular : plural ?? singular + "s")}";
}
