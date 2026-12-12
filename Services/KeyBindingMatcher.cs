using System;

namespace NameDayMascot.Services;

/// <summary>
/// 快捷键字符串的解析与匹配。
///
/// 配置格式：修饰键 + SharpHook KeyCode 枚举名，例如 Ctrl+Vc1、Ctrl+Shift+VcA、VcF1。
/// 单独抽出来是为了让 App 的全局派发和设置面板的格式校验共用同一套规则，
/// 也方便单元测试覆盖「多按一个 Shift 就不该触发」这类边界。
/// </summary>
public static class KeyBindingMatcher
{
    /// <summary>把 "Ctrl+Alt+Vc1" 拆成修饰键 + 主键，再与一次按键事件比较。</summary>
    public static bool Matches(string spec, KeyEvent e)
    {
        if (string.IsNullOrWhiteSpace(spec)) return false;

        var parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        string main = parts[^1];
        bool ctrl = false, alt = false, shift = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
            }
        }

        return string.Equals(main, e.Key, StringComparison.OrdinalIgnoreCase)
               && ctrl == e.Ctrl && alt == e.Alt && shift == e.Shift;
    }

    /// <summary>键名是否形如 [Ctrl+][Alt+][Shift+]VcXxx。</summary>
    public static bool IsValidSpec(string text)
    {
        string key = text.Trim();
        foreach (var mod in new[] { "ctrl+", "alt+", "shift+" })
        {
            while (key.StartsWith(mod, StringComparison.OrdinalIgnoreCase))
                key = key.Substring(mod.Length);
        }

        key = key.Trim();
        return key.Length > 2 && key.StartsWith("Vc", StringComparison.Ordinal);
    }
}
