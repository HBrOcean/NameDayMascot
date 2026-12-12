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
    // —— 桌宠页 ——
    private Control BuildPetPage()
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 14 };

        // 层级：最上层 / 最下层 / 自由
        var zBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        zBox.ItemsSource = new List<string> { "最上层", "最下层", "自由" };
        zBox.SelectedIndex = _config.ZOrder switch { "bottom" => 1, "free" => 2, _ => 0 };
        zBox.SelectionChanged += (_, __) =>
        {
            string z = zBox.SelectedIndex switch { 1 => "bottom", 2 => "free", _ => "top" };
            _pet.SetZOrder(z);
        };
        panel.Children.Add(Group("层级", Row("窗口位置", zBox)));

        // 位置自救：拔副屏 / 改分辨率后桌宠可能落在屏幕外，这是唯一的恢复入口
        var posPanel = new StackPanel { Spacing = 8 };
        posPanel.Children.Add(new TextBlock
        {
            Text = "桌宠跑到看不见的地方时（比如拔掉副屏、换过分辨率），点这里把它拉回主屏右下角。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = _txtSecondary,
        });
        var resetPosBtn = new Button
        {
            Content = "重置到右下角",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        resetPosBtn.Click += (_, __) => _pet.ResetPosition();
        posPanel.Children.Add(resetPosBtn);
        panel.Children.Add(Group("找回位置", posPanel));

        // 缩放：滑块 + 右侧实时百分比
        var scalePercent = new TextBlock
        {
            Text = FormatPercent(_config.Scale),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var scaleGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,52") };
        var scaleSlider = MakeSlider(_config.Scale, 0.05, 2.0, v =>
        {
            _config.Scale = v;
            _pet.SetScale(v);
            scalePercent.Text = FormatPercent(v);
        }, 0.01);   // 吸附到 1% 档，配置里存的就是整数百分比
        scaleGrid.Children.Add(scaleSlider);
        Grid.SetColumn(scalePercent, 1);
        scaleGrid.Children.Add(scalePercent);

        panel.Children.Add(Group("缩放", scaleGrid));

        var toggles = new StackPanel { Spacing = 8 };
        toggles.Children.Add(MakeCheck("在任务栏显示图标", _config.ShowInTaskbar,
            v => _pet.SetShowInTaskbar(v), "在 Windows 任务栏上显示一个图标，方便从一堆窗口里切回来"));
        toggles.Children.Add(MakeCheck("禁止拖动（锁定位置）", _config.LockPosition,
            v => _pet.SetLockPosition(v), "锁住窗口位置，怎么拖都不动；单击仍然会触发动作"));
        toggles.Children.Add(MakeCheck("鼠标穿透（点击落到桌面）", _config.MouseThrough,
            v => _pet.SetMouseThrough(v), "点击直接穿到下层窗口。开着它就没法拖动角色了（仅 Windows）"));
        toggles.Children.Add(MakeCheck("上下浮动", _config.Bobbing,
            v => _pet.SetBobbing(v), "角色会轻微上下漂浮，像在呼吸"));
        toggles.Children.Add(MakeCheck("水平翻转", _config.Flip,
            v => _pet.SetFlip(v), "左右镜像，让角色面朝另一边"));
        toggles.Children.Add(MakeCheck("窗口随动作变化", _config.DynamicSize,
            v => _pet.SetDynamicSize(v),
            "动作幅度变大时窗口跟着长大，动作结束再慢慢缩回，不会把角色裁掉。"
            + "关掉则窗口尺寸恒定（更省 CPU，拖动时也更稳）"));
        toggles.Children.Add(MakeCheck("允许点击触发动画", _config.Clickable,
            v => _config.Clickable = v, "单击角色时随机播放一个动作"));
        toggles.Children.Add(MakeCheck("动作锁定（播完再回待机）", _config.LockOnAction,
            v => _config.LockOnAction = v, "动作必须完整播完才响应下一个请求，避免动画被打断"));
        toggles.Children.Add(MakeCheck("屏幕边缘吸附", _config.SnapToEdge,
            v => _config.SnapToEdge = v,
            "拖动结束后自动贴到最近的屏幕边缘（默认关闭）。关掉后窗口可以随意摆放，也可以拖到屏幕外"));
        toggles.Children.Add(MakeCheck("开机自启", _config.AutoStart, v =>
        {
            _config.AutoStart = v;
            AutoStartService.SetEnabled(v);
        }, "随系统启动自动运行"));
        panel.Children.Add(Group("行为", toggles));

        // —— 定时随机动作 ——
        var autoPanel = new StackPanel { Spacing = 8 };
        autoPanel.Children.Add(MakeCheck("定时随机动作", _config.AutoPlay,
            v => _pet.SetAutoPlay(v),
            "每隔一段时间自动随机播一个动作，让角色看起来是活的。"
            + "点角色、按快捷键、从托盘或右键选动作，都会让它重新计时。"));

        var autoSecText = new TextBlock
        {
            Text = FormatSeconds(_config.AutoPlayIntervalSeconds),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var autoGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,52") };
        var autoSlider = MakeSlider(_config.AutoPlayIntervalSeconds, 5, 180, v =>
        {
            _pet.SetAutoPlayInterval(v);
            autoSecText.Text = FormatSeconds(v);
        }, 5);   // 吸附到 5 秒档
        autoGrid.Children.Add(autoSlider);
        Grid.SetColumn(autoSecText, 1);
        autoGrid.Children.Add(autoSecText);

        autoPanel.Children.Add(Row("间隔", autoGrid));
        panel.Children.Add(Group("定时动作", autoPanel));

        // —— 语音 ——
        var voicePanel = new StackPanel { Spacing = 8 };

        var voiceHint = new TextBlock { Text = "", FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

        void RefreshVoiceHint()
        {
            int n = _pet.VoiceAvailableCount;
            voiceHint.Text = n > 0
                ? $"当前皮肤在这个语言下有 {n} 条语音"
                : "当前皮肤这个语言下没有语音 —— 用 tools/fetch_voice.py 下载后会出现在这里";
        }

        voicePanel.Children.Add(MakeCheck("启用语音", _config.VoiceEnabled, v =>
        {
            _pet.SetVoiceEnabled(v);
            RefreshVoiceHint();
        }, "桌宠会说话。素材放在 Assets/characters/{角色ID}/voice/{语言}/ 下，"
           + "用 tools/fetch_voice.py 从 UTTU 下载（保留源站原文件，不做转码）。"));

        // 语言下拉：显示名给人看，索引映射回 en/zh/jp/kr
        var voiceLangLabels = VoiceCatalog.Languages.Select(VoiceCatalog.DisplayName).ToList();
        var voiceLangBox = new ComboBox
        {
            ItemsSource = voiceLangLabels,
            MinWidth = 150,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        int curLangIdx = Array.IndexOf(VoiceCatalog.Languages,
            string.IsNullOrWhiteSpace(_config.VoiceLanguage) ? "en" : _config.VoiceLanguage);
        voiceLangBox.SelectedIndex = curLangIdx < 0 ? 0 : curLangIdx;

        voiceLangBox.SelectionChanged += (_, __) =>
        {
            int i = voiceLangBox.SelectedIndex;
            if (i < 0 || i >= VoiceCatalog.Languages.Length) return;
            _pet.SetVoiceLanguage(VoiceCatalog.Languages[i]);
            RefreshVoiceHint();
        };

        voicePanel.Children.Add(Row("语言", voiceLangBox));
        voicePanel.Children.Add(voiceHint);
        RefreshVoiceHint();

        // 音量
        var voiceVolText = new TextBlock
        {
            Text = $"{(int)(_config.VoiceVolume * 100)}%",
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var voiceVolGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,52") };
        var voiceVolSlider = MakeSlider(_config.VoiceVolume, 0, 1, v =>
        {
            _pet.SetVoiceVolume(v);
            voiceVolText.Text = $"{(int)(v * 100)}%";
        }, 0.05);
        voiceVolGrid.Children.Add(voiceVolSlider);
        Grid.SetColumn(voiceVolText, 1);
        voiceVolGrid.Children.Add(voiceVolText);
        voicePanel.Children.Add(Row("音量", voiceVolGrid));

        // 试听 + 重新扫描（横向排两个按钮）
        var voiceBtnPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var voiceTryBtn = new Button { Content = "试听一句" };
        voiceTryBtn.Click += (_, __) =>
        {
            if (!_config.VoiceEnabled) _pet.SetVoiceEnabled(true);   // 试听就别跟开关较劲
            _pet.SpeakNow();
        };
        voiceBtnPanel.Children.Add(voiceTryBtn);

        var voiceRescanBtn = new Button { Content = "重新扫描素材" };
        voiceRescanBtn.Click += (_, __) =>
        {
            _pet.RescanVoice();
            RefreshVoiceHint();
        };
        voiceBtnPanel.Children.Add(voiceRescanBtn);
        voicePanel.Children.Add(Row("操作", voiceBtnPanel));

        voicePanel.Children.Add(MakeCheck("点击时说一句", _config.VoiceOnClick,
            v => _pet.SetVoiceOnClick(v), "单击角色时随机说一句话。"));

        voicePanel.Children.Add(MakeCheck("播动作时说一句", _config.VoiceOnAction,
            v => _pet.SetVoiceOnAction(v),
            "播放技能/特殊动作时顺带说一句（待机、睡觉、躺下这类状态动作不播）。"));

        voicePanel.Children.Add(MakeCheck("显示台词气泡", _config.VoiceShowLine,
            v => _pet.SetVoiceShowLine(v),
            "说话时在角色头顶显示台词（需要语音目录里有同名 .txt 台词文件）。"));

        voicePanel.Children.Add(MakeCheck("定时语音", _config.VoiceAutoPlay,
            v => _pet.SetVoiceAutoPlay(v), "每隔一段时间自动随机说一句，像在自言自语。"));

        var voiceSecText = new TextBlock
        {
            Text = FormatSeconds(_config.VoiceIntervalSeconds),
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var voiceGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,52") };
        var voiceSlider = MakeSlider(_config.VoiceIntervalSeconds, 10, 600, v =>
        {
            _pet.SetVoiceInterval(v);
            voiceSecText.Text = FormatSeconds(v);
        }, 5);
        voiceGrid.Children.Add(voiceSlider);
        Grid.SetColumn(voiceSecText, 1);
        voiceGrid.Children.Add(voiceSecText);
        voicePanel.Children.Add(Row("间隔", voiceGrid));

        panel.Children.Add(Group("语音", voicePanel));

        // 外观：玻璃模式（影响本设置面板的透明度）
        var appearance = new StackPanel { Spacing = 8 };
        appearance.Children.Add(MakeCheck("半透明面板（Mica / 亚克力）", _config.GlassMode, v =>
        {
            _config.GlassMode = v;
            ApplyWindowMaterial(v);
        }));
        panel.Children.Add(Group("外观", appearance));

        var anims = new List<string>(_pet.AnimationNames);
        var animPanel = new StackPanel { Spacing = 10 };
        animPanel.Children.Add(Row("待机动画", MakeAnimBox(_idleBox, anims, _config.IdleAnimation,
            v => _config.IdleAnimation = v, allowRandom: false)));
        animPanel.Children.Add(Row("点击动作", MakeAnimBox(_clickBox, anims, _config.ClickAnimation,
            v => _config.ClickAnimation = v, allowRandom: true)));
        panel.Children.Add(Group("动作", animPanel));

        return new ScrollViewer { Content = panel };
    }
}
