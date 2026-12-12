using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using NavPath = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;   // TransformOperations
using Avalonia.Styling;                // Style / Setter / Selector
using NameDayMascot.Config;
using NameDayMascot.Services;

// Avalonia.Input 里也有一个 KeyBinding（XAML 手势绑定用），
// 而下面用 Avalonia.Input 只是为了 Cursor / StandardCursorType。
// 不指定别名的话，所有 KeyBinding 都会报 CS0104「不明确的引用」。
using KeyBinding = NameDayMascot.Config.KeyBinding;

namespace NameDayMascot.Views;

public partial class SettingsWindow
{
    // —— 按键页 ——
    private Control BuildKeyPage()
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };

        var hint = new TextBlock
        {
            Text = "按键触发动作（全局监听，多个动作随机播一个）",
            Opacity = 0.7,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        ToolTip.SetTip(hint,
            "按键格式：修饰键 + Vc键名\n" +
            "例：Ctrl+Vc1、Ctrl+Shift+VcA、VcF1（无修饰键）\n" +
            "动作可以填多个，用逗号分隔，触发时随机挑一个。");
        ToolTip.SetShowDelay(hint, 300);
        panel.Children.Add(hint);

        foreach (var kb in _config.KeyBindings)
            _keyRows.Children.Add(BuildKeyRow(kb));
        panel.Children.Add(_keyRows);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var addBtn = new Button { Content = "＋ 添加" };
        addBtn.Click += (_, __) => AddBinding();
        btnRow.Children.Add(addBtn);

        var resetBtn = new Button { Content = "恢复默认" };
        ToolTip.SetTip(resetBtn, "清空当前所有绑定，换回 10 条默认快捷键（Ctrl+1/2/D/Q/B/G/H/I/P/S）");
        ToolTip.SetShowDelay(resetBtn, 300);
        resetBtn.Click += (_, __) =>
        {
            _config.KeyBindings.Clear();
            _config.KeyBindings.AddRange(AppConfig.CreateDefaultBindings());
            _config.DefaultKeysApplied = true;
            ConfigStore.Save(_config);

            _keyRows.Children.Clear();
            foreach (var kb in _config.KeyBindings)
                _keyRows.Children.Add(BuildKeyRow(kb));

            _onBindingsChanged?.Invoke();
        };
        btnRow.Children.Add(resetBtn);

        panel.Children.Add(btnRow);

        return new ScrollViewer { Content = panel };
    }

    /// <summary>
    /// 一条按键绑定 = 两行卡片。
    /// 第一行：按键 + 启用 + 删除；第二行：动作下拉 + 追加；下面一排是已选动作的可删标签。
    /// 520 设计宽度下一行塞不下"按键 + 两个下拉 + 两个按钮"，所以纵向拆开。
    /// </summary>
    private Control BuildKeyRow(KeyBinding kb)
    {
        var anims = new List<string>(_pet.AnimationNames);

        // ———— 第一行：按键 / 启用 / 删除 ————
        var keyBox = new TextBox
        {
            Text = kb.Key,
            Watermark = "如 Ctrl+Vc1",
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 键名格式校验：修饰键之后必须是 Vc 开头的键名（SharpHook 的 KeyCode 命名）。
        // 写成 "Ctrl+v" 这种"看着对但不生效"的形式时背景标红，否则用户会以为快捷键坏了。
        void ValidateKey()
        {
            string text = (keyBox.Text ?? "").Trim();
            bool ok = text.Length == 0 || KeyBindingMatcher.IsValidSpec(text);
            keyBox.Background = ok
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromArgb(36, 194, 59, 50));
            ToolTip.SetTip(keyBox, ok ? null : "格式应为 修饰键+Vc键名，例如 Ctrl+Vc1、Ctrl+Shift+VcA");
            ToolTip.SetShowDelay(keyBox, 200);
        }

        keyBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            kb.Key = keyBox.Text ?? "";
            ValidateKey();
            _onBindingsChanged?.Invoke();
        };
        ValidateKey();

        var enableBox = new CheckBox
        {
            IsChecked = kb.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(6, 0),
        };
        ToolTip.SetTip(enableBox, "取消勾选即临时停用这条绑定，不用删掉");
        ToolTip.SetShowDelay(enableBox, 300);
        enableBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != ToggleButton.IsCheckedProperty) return;
            kb.Enabled = enableBox.IsChecked == true;
            ConfigStore.Save(_config);
            _onBindingsChanged?.Invoke();
        };

        var delBtn = new Button { Content = "✕", Padding = new Thickness(4) };
        Border? card = null;
        delBtn.Click += (_, __) =>
        {
            _config.KeyBindings.Remove(kb);
            if (card != null) _keyRows.Children.Remove(card);
            ConfigStore.Save(_config);
            _onBindingsChanged?.Invoke();
        };

        var line1 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,auto,32") };
        line1.Children.Add(keyBox);
        Grid.SetColumn(enableBox, 1);
        line1.Children.Add(enableBox);
        Grid.SetColumn(delBtn, 2);
        line1.Children.Add(delBtn);

        // ———— 第二行：动作下拉 + 追加 ————
        var pickBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            PlaceholderText = "选一个动作",
        };

        var addBtn = new Button { Content = "＋", Padding = new Thickness(8, 4) };
        ToolTip.SetTip(addBtn, "把选中的动作加入这条绑定。可以加多个，触发时随机播一个");
        ToolTip.SetShowDelay(addBtn, 300);

        var line2 = new Grid { ColumnDefinitions = new ColumnDefinitions("auto,*,32") };
        line2.Children.Add(new TextBlock
        {
            Text = "动作",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12,
            Opacity = 0.8,
        });
        Grid.SetColumn(pickBox, 1);
        line2.Children.Add(pickBox);
        Grid.SetColumn(addBtn, 2);
        line2.Children.Add(addBtn);

        // ———— 已选动作标签 ————
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };

        void Persist()
        {
            ConfigStore.Save(_config);
            _onBindingsChanged?.Invoke();
        }

        // 下拉项 = 当前皮肤的动画名 + 这条绑定里残留的旧动作（换过皮肤后可能已不存在）
        void FillPickBox()
        {
            var items = new List<string>(anims);
            foreach (string a in kb.Actions)
                if (!items.Contains(a)) items.Add(a);
            pickBox.ItemsSource = items;
            // 默认不选中：这里只是「准备添加的动作」，预选第一项会让人误以为
            // 当前绑定就是 born，和下面的动作标签对不上。
            pickBox.SelectedIndex = -1;
        }

        void RebuildChips()
        {
            chips.Children.Clear();

            if (kb.Actions.Count == 0)
            {
                chips.Children.Add(new TextBlock
                {
                    Text = "还没选动作 —— 触发时不会播放",
                    FontSize = 11,
                    Opacity = 0.55,
                });
                return;
            }

            // ToList：删除按钮的 Click 会改 kb.Actions，遍历时先取快照
            foreach (string act in kb.Actions.ToList())
            {
                bool known = anims.Contains(act);

                var label = new TextBlock
                {
                    Text = act,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = known ? _txtPrimary : _danger,
                };
                if (!known)
                {
                    ToolTip.SetTip(label, "当前皮肤里没有这个动画名（换皮肤后失效了），点 × 移除");
                    ToolTip.SetShowDelay(label, 200);
                }

                var close = new Button
                {
                    Content = "×",
                    FontSize = 11,
                    Padding = new Thickness(3, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTip.SetTip(close, "从这条绑定里移除这个动作");
                close.Click += (_, __) =>
                {
                    kb.Actions.Remove(act);
                    RebuildChips();
                    Persist();
                };

                var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                inner.Children.Add(label);
                inner.Children.Add(close);

                chips.Children.Add(new Border
                {
                    Background = known ? _accentSoft : new SolidColorBrush(Color.FromArgb(36, 194, 59, 50)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 2, 2, 2),
                    Margin = new Thickness(0, 0, 6, 4),
                    Child = inner,
                });
            }
        }

        addBtn.Click += (_, __) =>
        {
            if (pickBox.SelectedItem is not string act) return;
            if (kb.Actions.Contains(act)) return;
            kb.Actions.Add(act);
            RebuildChips();
            Persist();
        };

        FillPickBox();
        RebuildChips();

        // ———— 组装 ————
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(line1);
        stack.Children.Add(line2);
        stack.Children.Add(chips);

        card = new Border { Child = stack };
        card.Classes.Add("keyrow");
        return card!;
    }

    private void AddBinding()
    {
        var anims = _pet.AnimationNames;
        string act = anims.Count > 0 ? anims[0] : "";
        var kb = new KeyBinding { Key = "", Actions = new List<string> { act }, Enabled = true };
        _config.KeyBindings.Add(kb);
        _keyRows.Children.Add(BuildKeyRow(kb));
        ConfigStore.Save(_config);
        _onBindingsChanged?.Invoke();
    }
}
