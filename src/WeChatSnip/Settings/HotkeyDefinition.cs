using System;
using System.Text;
using System.Windows.Input;

namespace WeChatSnip.Settings;

/// <summary>
/// 一个可注册的全局快捷键，例如 Ctrl+Alt+A。
/// </summary>
public sealed class HotkeyDefinition
{
    public ModifierKeys Modifiers { get; }
    public Key Key { get; }

    public int VirtualKey => KeyInterop.VirtualKeyFromKey(Key);

    public HotkeyDefinition(ModifierKeys modifiers, Key key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if ((Modifiers & ModifierKeys.Control) != 0) sb.Append("Ctrl+");
        if ((Modifiers & ModifierKeys.Alt) != 0) sb.Append("Alt+");
        if ((Modifiers & ModifierKeys.Shift) != 0) sb.Append("Shift+");
        if ((Modifiers & ModifierKeys.Windows) != 0) sb.Append("Win+");
        sb.Append(KeyName(Key));
        return sb.ToString();
    }

    public static string KeyName(Key key)
    {
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        return key.ToString();
    }

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System or Key.None or
        Key.ImeProcessed or Key.DeadCharProcessed;

    private static bool IsAllowedKey(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return true;
        if (key >= Key.D0 && key <= Key.D9) return true;
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return true;
        if (key >= Key.F1 && key <= Key.F12) return true;
        return false;
    }

    public static bool IsSupported(ModifierKeys modifiers, Key key, out string error)
    {
        if (modifiers == ModifierKeys.None)
        {
            error = "至少需要 Ctrl / Alt / Shift / Win 中的一个修饰键。";
            return false;
        }

        if (!IsAllowedKey(key))
        {
            error = "只支持字母、数字、小键盘数字和 F1~F12。";
            return false;
        }

        if (key == Key.F4 && (modifiers & ModifierKeys.Alt) != 0)
        {
            error = "Alt+F4 是系统关闭窗口的快捷键，请换一个。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 覆盖层快捷键的合法性：允许没有修饰键的单键，但只接受字母 / 数字 / F1~F12，
    /// 并且不允许 Win 组合（会被系统先截走）。
    /// </summary>
    public static bool IsSupportedOverlay(ModifierKeys modifiers, Key key, out string error)
    {
        if (!IsAllowedKey(key))
        {
            error = "只支持字母、数字、小键盘数字和 F1~F12。";
            return false;
        }

        if (key == Key.F4 && (modifiers & ModifierKeys.Alt) != 0)
        {
            error = "Alt+F4 是系统关闭窗口的快捷键，请换一个。";
            return false;
        }

        if ((modifiers & ModifierKeys.Windows) != 0)
        {
            error = "带 Win 的组合会被系统占用，请换一个。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryParse(string? text, out HotkeyDefinition? hotkey) =>
        TryParseInternal(text, requireModifier: true, out hotkey);

    /// <summary>
    /// 宽松解析：允许没有修饰键的单键（例如覆盖层里的 "W"），仍然只接受
    /// 字母 / 数字 / F1~F12。全局热键请用 <see cref="TryParse"/>。
    /// </summary>
    public static bool TryParseAny(string? text, out HotkeyDefinition? hotkey) =>
        TryParseInternal(text, requireModifier: false, out hotkey);

    private static bool TryParseInternal(string? text, bool requireModifier, out HotkeyDefinition? hotkey)
    {
        hotkey = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var modifiers = ModifierKeys.None;
        Key key = Key.None;
        var sawKey = false;

        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;

            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModifierKeys.Control;
                    continue;
                case "alt":
                    modifiers |= ModifierKeys.Alt;
                    continue;
                case "shift":
                    modifiers |= ModifierKeys.Shift;
                    continue;
                case "win":
                case "windows":
                    modifiers |= ModifierKeys.Windows;
                    continue;
            }

            if (sawKey) return false;

            Key parsed;
            if (part.Length == 1 && part[0] >= '0' && part[0] <= '9')
            {
                parsed = Key.D0 + (part[0] - '0');
            }
            else if (!Enum.TryParse(part, ignoreCase: true, out parsed))
            {
                return false;
            }

            key = parsed;
            sawKey = true;
        }

        if (!sawKey) return false;

        if (requireModifier)
        {
            if (!IsSupported(modifiers, key, out _)) return false;
        }
        else if (!IsAllowedKey(key))
        {
            return false;
        }

        hotkey = new HotkeyDefinition(modifiers, key);
        return true;
    }
}
