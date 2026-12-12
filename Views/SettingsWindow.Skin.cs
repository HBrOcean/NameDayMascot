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
    // —— 皮肤页：卡片网格 ——
    private Control BuildSkinPage()
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };

        _skinCountText = new TextBlock
        {
            Text = SkinHeaderText(),
            FontSize = 12,
            Foreground = _txtSecondary,
        };
        panel.Children.Add(_skinCountText);

        // 用 UniformGrid 而不是 WrapPanel：卡片按列等分宽度，
        // 不会因为边框/字体多占一两个像素就把最后一张挤到下一行。
        // Columns 固定 3、Rows 留 0 —— 行数由子元素个数自动算，扫到几套都能正确折行。
        _skinGrid = new UniformGrid { Columns = 3 };
        RebuildSkinGrid();
        panel.Children.Add(_skinGrid);

        // 皮肤资源管理
        var manage = new StackPanel { Spacing = 8 };
        manage.Children.Add(new TextBlock
        {
            Text = "想换自己的模型？在皮肤文件夹里建一个子目录，放入同名的 .atlas / .skel / 图集即可，"
                   + "重启或点「刷新列表」就会被扫描到。目录里放一个 display.txt（单行）可自定义显示名。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = _txtSecondary,
        });

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        var openDirBtn = new Button { Content = "打开皮肤文件夹" };
        openDirBtn.Click += (_, __) => OpenSkinFolder();
        btnRow.Children.Add(openDirBtn);

        var refreshBtn = new Button { Content = "刷新列表" };
        ToolTip.SetTip(refreshBtn, "重新扫描皮肤目录，把新加入或已删除的皮肤同步到列表");
        ToolTip.SetShowDelay(refreshBtn, 300);
        refreshBtn.Click += (_, __) =>
        {
            SkinCatalog.Invalidate();
            RebuildSkinGrid();
            RefreshSkinSelection();
        };
        btnRow.Children.Add(refreshBtn);

        var rebuildBtn = new Button { Content = "重建预览图" };
        rebuildBtn.Click += async (_, __) =>
        {
            rebuildBtn.IsEnabled = false;
            rebuildBtn.Content = "重建中…";
            try
            {
                SkinThumbnails.ClearCache();
                await ReloadSkinThumbnailsAsync();
            }
            catch (Exception ex) { Logger.Error("[Thumb] 重建预览图失败", ex); }
            finally
            {
                rebuildBtn.Content = "重建预览图";
                rebuildBtn.IsEnabled = true;
            }
        };
        btnRow.Children.Add(rebuildBtn);

        manage.Children.Add(btnRow);
        panel.Children.Add(Group("皮肤资源", manage));

        return new ScrollViewer { Content = panel };
    }

    /// <summary>按当前扫描结果整块重建卡片（皮肤增删后调用）。</summary>
    private void RebuildSkinGrid()
    {
        if (_skinGrid == null) return;

        _skinGrid.Children.Clear();
        _skinCards.Clear();
        _skinImages.Clear();

        foreach (var entry in SkinCatalog.All)
            _skinGrid.Children.Add(BuildSkinCard(entry));

        if (_skinCountText != null) _skinCountText.Text = SkinHeaderText();
    }

    private static string SkinHeaderText()
    {
        var all = SkinCatalog.All;
        int usable = all.Count(e => e.IsUsable);
        return usable == all.Count
            ? $"{all.Count} 套装扮 · 点击卡片立即切换"
            : $"{all.Count} 套装扮（{usable} 套可用）· 点击卡片立即切换";
    }

    private Control BuildSkinCard(SkinEntry entry)
    {
        string skinId = entry.Id;
        bool usable = entry.IsUsable;

        // 缩略图还没出来时，这块浅色圆角块就是占位；出图后被图片自然盖住
        var imgHost = new Border
        {
            Height = 148,
            CornerRadius = new CornerRadius(8),
            Background = _keyRowBg,
        };

        if (usable)
        {
            var image = new Image
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            imgHost.Child = image;
            _skinImages[skinId] = image;

            // 缓存命中就同步出图（读一张小 PNG，几毫秒）；
            // 未命中扔到线程池渲染，绝不阻塞界面构造。
            var cached = SkinThumbnails.TryGetCached(skinId);
            if (cached != null) image.Source = cached;
            else _ = LoadThumbnailAsync(skinId, image);
        }
        else
        {
            imgHost.Child = new TextBlock
            {
                Text = "资源缺失",
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = _txtSecondary,
            };
        }

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(imgHost);
        stack.Children.Add(new TextBlock
        {
            Text = entry.DisplayName,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = usable ? _txtPrimary : _txtSecondary,
        });

        bool selected = string.Equals(skinId, _config.Skin, StringComparison.OrdinalIgnoreCase);
        var card = new Border
        {
            Child = stack,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(12),
            Background = SkinCardBg(selected),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = SkinCardBorder(selected),
            Opacity = usable ? 1.0 : 0.55,
            RenderTransformOrigin = RelativePoint.Center,
            Transitions = new Transitions
            {
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(120),
                    Easing = new CubicEaseOut(),
                },
            },
        };
        card.Classes.Add("skinCard");

        if (usable)
        {
            card.Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(card, selected ? "当前正在使用" : "点击切换到这套装扮");
            card.PointerPressed += (_, __) =>
            {
                if (string.Equals(_config.Skin, skinId, StringComparison.OrdinalIgnoreCase)) return;
                _onSwitchSkin(skinId);
                RefreshSkinSelection();
            };
        }
        else
        {
            ToolTip.SetTip(card, $"目录 {entry.Dir ?? "(未找到)"} 里缺少 {skinId}.atlas 或 {skinId}.skel");
            ToolTip.SetShowDelay(card, 200);
        }

        _skinCards[skinId] = card;
        return card;
    }

    /// <summary>
    /// 后台渲染缩略图。图集是 512×1024，解一套要几十毫秒，
    /// 三套连着解会把 UI 线程卡住小半秒，所以放到线程池做。
    /// 渲染尺寸是显示的 2 倍，任何 DPI 缩放下都不糊。
    /// </summary>
    private static async Task LoadThumbnailAsync(string skinId, Image target)
    {
        try
        {
            string? dir = NameDayMascot.App.FindCharacterDir(skinId);
            if (dir == null) return;

            var bmp = await Task.Run(() => SkinThumbnails.Get(skinId, dir));
            if (bmp != null) target.Source = bmp;
        }
        catch (Exception ex) { Logger.Error($"[Thumb] 异步渲染 {skinId} 失败", ex); }
    }

    /// <summary>清缓存后重新载入所有预览图。</summary>
    private async Task ReloadSkinThumbnailsAsync()
    {
        foreach (var kv in _skinImages)
        {
            string? dir = NameDayMascot.App.FindCharacterDir(kv.Key);
            if (dir == null) continue;
            try
            {
                var bmp = await Task.Run(() => SkinThumbnails.Get(kv.Key, dir));
                if (bmp != null) kv.Value.Source = bmp;
            }
            catch (Exception ex) { Logger.Error($"[Thumb] 重建 {kv.Key} 失败", ex); }
        }
    }

    /// <summary>用资源管理器打开皮肤目录（跨平台：Windows 资源管理器 / macOS Finder / Linux 文件管理器）。</summary>
    private static void OpenSkinFolder()
    {
        try
        {
            string target = SkinCatalog.RootCandidates().First();

            if (!Directory.Exists(target))
            {
                // 发布包里可能还没有 characters 子目录，这时开它的上一级（Assets/）
                string? parent = System.IO.Path.GetDirectoryName(target);
                if (parent != null && Directory.Exists(parent)) target = parent;
                else
                {
                    Logger.Log($"[Skin] 皮肤目录不存在：{target}");
                    return;
                }
            }

            // UseShellExecute 让系统自己挑默认文件管理器，不用分平台判断
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Error("[Skin] 打开皮肤文件夹失败", ex); }
    }

    private IBrush SkinCardBg(bool selected)
        => selected ? _accentSoft : _cardBg;

    private IBrush SkinCardBorder(bool selected)
        => selected ? _accent : _cardBorder;

    /// <summary>切换皮肤后刷新卡片高亮（只改视觉，不动配置）。</summary>
    private void RefreshSkinSelection()
    {
        foreach (var kv in _skinCards)
        {
            bool sel = string.Equals(kv.Key, _config.Skin, StringComparison.OrdinalIgnoreCase);
            var card = kv.Value;
            card.Background = SkinCardBg(sel);
            card.BorderThickness = new Thickness(sel ? 2 : 1);
            card.BorderBrush = SkinCardBorder(sel);
            if (card.Opacity > 0.9)   // 资源缺失的卡片保持"不可用"的提示，不覆盖
                ToolTip.SetTip(card, sel ? "当前正在使用" : "点击切换到这套装扮");
        }
    }
}
