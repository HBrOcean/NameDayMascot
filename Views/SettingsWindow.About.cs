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
    // —— 关于页 ——
    private Control BuildAboutPage()
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };

        var hero = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        hero.Children.Add(new TextBlock
        {
            Text = "NameDayMascot",
            FontSize = 26,
            FontWeight = FontWeight.Bold,
            Foreground = _txtPrimary,
        });
        hero.Children.Add(new TextBlock
        {
            Text = "Avalonia · spine-csharp · SkiaSharp",
            FontSize = 12,
            Foreground = _txtSecondary,
        });
        panel.Children.Add(hero);

        // 版本与更新
        var updatePanel = new StackPanel { Spacing = 10 };
        var versionText = new TextBlock
        {
            Text = "当前版本 v" + UpdateChecker.CurrentVersion,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _txtPrimary,
        };
        var updateBtn = new Button { Content = "检查更新" };
        var installBtn = new Button { Content = "下载并安装", IsVisible = false };
        var releaseBtn = new Button { Content = "打开发布页", IsVisible = false };

        var updateResult = new TextBlock
        {
            FontSize = 12,
            Foreground = _txtSecondary,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 560,
        };

        string releaseUrl = UpdateChecker.ReleasesUrl;
        void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                updateResult.Text = "无法打开浏览器：" + url;
                Logger.Error("[Update] 打开链接失败", ex);
            }
        }

        releaseBtn.Click += (_, __) => OpenUrl(releaseUrl);

        updateBtn.Click += async (_, __) =>
        {
            updateBtn.IsEnabled = false;
            installBtn.IsVisible = false;
            releaseBtn.IsVisible = false;
            updateResult.Text = "正在检查…";
            try
            {
                var r = await UpdateService.CheckAsync();
                if (r.Error != null)
                {
                    updateResult.Text = "检查失败：" + r.Error;
                }
                else if (!r.HasUpdate)
                {
                    updateResult.Text = $"已是最新（{r.Current}）";
                }
                else
                {
                    releaseUrl = r.ReleaseUrl ?? UpdateChecker.ReleasesUrl;
                    updateResult.Text = r.CanAutoInstall
                        ? $"发现新版本 {r.Latest}（当前 {r.Current}），可以直接下载安装。"
                        : $"发现新版本 {r.Latest}（当前 {r.Current}）。便携版请到发布页下载。";
                    installBtn.IsVisible = r.CanAutoInstall;
                    releaseBtn.IsVisible = !r.CanAutoInstall;
                }
            }
            finally
            {
                updateBtn.IsEnabled = true;
            }
        };

        installBtn.Click += async (_, __) =>
        {
            installBtn.IsEnabled = false;
            updateBtn.IsEnabled = false;
            ConfigStore.Save(_config);   // 重启前把设置落盘

            var progress = new Progress<int>(p => updateResult.Text = $"正在下载更新… {p}%");
            bool ok = await UpdateService.DownloadAndApplyAsync(progress);
            if (!ok)
            {
                updateResult.Text = "自动安装不可用，请到发布页手动下载。";
                installBtn.IsVisible = false;
                releaseBtn.IsVisible = true;
                installBtn.IsEnabled = true;
                updateBtn.IsEnabled = true;
            }
            else
            {
                updateResult.Text = "正在安装并重启…";
            }
        };

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(updateBtn);
        actions.Children.Add(installBtn);
        actions.Children.Add(releaseBtn);
        updatePanel.Children.Add(versionText);
        updatePanel.Children.Add(actions);
        updatePanel.Children.Add(updateResult);
        updatePanel.Children.Add(new TextBlock
        {
            Text = "安装版支持应用内增量更新；便携版会引导到 GitHub Releases。",
            FontSize = 11,
            Foreground = _txtSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(Group("版本与更新", updatePanel));

        // 链接与版权
        var about = new StackPanel { Spacing = 8 };
        about.Children.Add(new TextBlock
        {
            Text = "一只住在桌面上的命名日 Q 版角色。单击它会动，也可以绑定全局按键。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = _txtPrimary,
        });

        var links = new WrapPanel { Orientation = Orientation.Horizontal };
        var repoBtn = new Button { Content = "GitHub 仓库" };
        repoBtn.Click += (_, __) => OpenUrl("https://github.com/HBrOcean/NameDayMascot");
        var licenseBtn = new Button { Content = "MIT 许可证" };
        licenseBtn.Click += (_, __) => OpenUrl("https://github.com/HBrOcean/NameDayMascot/blob/main/LICENSE");
        links.Children.Add(repoBtn);
        links.Children.Add(licenseBtn);
        about.Children.Add(links);

        about.Children.Add(new TextBlock
        {
            Text = "模型来源：UTTU「命名日」系列 · Spine 运行时：esotericsoftware/spine-runtimes\n"
                 + "角色素材版权归原权利方所有，仅供个人非商业使用。",
            FontSize = 11,
            Foreground = _txtSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(Group("关于", about));

        return new ScrollViewer { Content = panel };
    }
}
