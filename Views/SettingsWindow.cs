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
using Avalonia.Platform;               // PlatformSettings
using Avalonia.Styling;                // Style / Setter / Selector
using NameDayMascot.Config;
using NameDayMascot.Services;

// Avalonia.Input 里也有一个 KeyBinding（XAML 手势绑定用），
// 而下面用 Avalonia.Input 只是为了 Cursor / StandardCursorType。
// 不指定别名的话，所有 KeyBinding 都会报 CS0104「不明确的引用」。
using KeyBinding = NameDayMascot.Config.KeyBinding;

namespace NameDayMascot.Views;

/// <summary>设置面板：左侧导航 + 右侧分页，外观跟随系统 Fluent 主题。</summary>
public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private readonly PetWindow _pet;
    private readonly Action<string> _onSwitchSkin;

    /// <summary>绑定表变动后通知宿主刷新按键过滤（否则删/改绑定要等关窗口才生效）。</summary>
    private readonly Action? _onBindingsChanged;

    private readonly ComboBox _idleBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _clickBox = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _keyRows = new() { Spacing = 8 };

    // 皮肤卡片（用于切换后刷新高亮）与卡片内的图片控件（用于异步回填/重建）
    private readonly Dictionary<string, Border> _skinCards = new();
    private readonly Dictionary<string, Image> _skinImages = new();

    // 皮肤页的动态部分：扫描结果变了要整块重建
    private UniformGrid? _skinGrid;
    private TextBlock? _skinCountText;

    // 左侧导航与右侧页面宿主
    private readonly List<NavEntry> _navEntries = new();
    private TransitioningContentControl? _pageHost;
    private TextBlock? _pageTitle;
    private TextBlock? _pageSubtitle;
    private Border? _windowFrame;
    private bool _dark;
    private bool _glassOn;

    // 主题色板：构造时按系统明暗选一套，避免散落各处的硬编码暖色
    private IBrush _txtPrimary = Brushes.Black;
    private IBrush _txtSecondary = Brushes.Gray;
    private IBrush _cardBg = Brushes.White;
    private IBrush _cardBorder = Brushes.LightGray;
    private IBrush _accent = Brushes.MediumPurple;
    private IBrush _accentSoft = Brushes.Lavender;
    private IBrush _danger = Brushes.IndianRed;
    private IBrush _keyRowBg = Brushes.White;

    // 刷新动画下拉时临时屏蔽回调，避免"自动选中第一项"被误写成用户配置
    private bool _suppressAnimChange;

    public SettingsWindow(AppConfig config, PetWindow pet, Action<string> onSwitchSkin,
                          Action? onBindingsChanged = null)
    {
        _config = config;
        _pet = pet;
        _onSwitchSkin = onSwitchSkin;
        _onBindingsChanged = onBindingsChanged;

        InitPalette();

        Title = "NameDayMascot 设置";
        Icon = AppIcons.Load("app.png");
        FontFamily = new FontFamily("Inter, Microsoft YaHei UI, PingFang SC, Noto Sans CJK SC, sans-serif");
        FontSize = 13;

        Width = 880;
        Height = 640;
        MinWidth = 760;
        MinHeight = 520;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ApplyWindowMaterial(_config.GlassMode);

        BuildStyles();
        Content = BuildShell();

        // Mica 不可用时把面板底色调实一点，避免桌宠背景透过来影响阅读
        Opened += (_, __) =>
        {
            // 没有 Mica / 亚克力时，透明窗口在部分系统上会露出黑底；
            // 这时把窗口和内容一起调成不透明，保证可读性优先。
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Background = new SolidColorBrush(WindowSurfaceColor(255));
                if (_windowFrame != null)
                    _windowFrame.Background = new SolidColorBrush(WindowSurfaceColor(246));
            }
        };

        Closed += (_, __) => ConfigStore.Save(_config);
    }

    /// <summary>
    /// 明暗色板。FluentAvaloniaTheme 会跟随系统主题，
    /// 这里同步取一套中性色，保证自绘卡片和文字也一起变。
    /// </summary>
    private void InitPalette()
    {
        // ActualThemeVariant 在「跟随系统」时可能是 Default，
        // 真正的明暗要从平台设置里取，否则深色系统下自绘卡片会仍然是浅色。
        var variant = Application.Current?.ActualThemeVariant;
        bool platformDark = Application.Current?.PlatformSettings?
            .GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;

        _dark = variant == ThemeVariant.Dark || (variant == ThemeVariant.Default && platformDark);
        if (_dark)
        {
            _txtPrimary = new SolidColorBrush(Color.Parse("#F2F2F5"));
            _txtSecondary = new SolidColorBrush(Color.Parse("#B4B4BE"));
            _cardBg = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            _cardBorder = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
            _accent = new SolidColorBrush(Color.Parse("#8B7FFF"));
            _accentSoft = new SolidColorBrush(Color.FromArgb(38, 139, 127, 255));
            _danger = new SolidColorBrush(Color.Parse("#FF8A80"));
            _keyRowBg = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255));
        }
        else
        {
            _txtPrimary = new SolidColorBrush(Color.Parse("#1B1B1F"));
            _txtSecondary = new SolidColorBrush(Color.Parse("#5F5F6B"));
            _cardBg = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255));
            _cardBorder = new SolidColorBrush(Color.FromArgb(22, 0, 0, 0));
            _accent = new SolidColorBrush(Color.Parse("#4B3FE3"));
            _accentSoft = new SolidColorBrush(Color.FromArgb(30, 75, 63, 227));
            _danger = new SolidColorBrush(Color.Parse("#C23B32"));
            _keyRowBg = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
        }
    }

    private Color WindowSurfaceColor(byte alpha)
        => _dark
            ? Color.FromArgb(alpha, 28, 28, 32)
            : Color.FromArgb(alpha, 247, 247, 250);

    /// <summary>
    /// Mica → 亚克力 → 模糊 → 无，按平台支持度依次回退。
    /// 窗口本身透明，真正的底色画在 _windowFrame 上，这样材质才能透出来。
    /// </summary>
    private void ApplyWindowMaterial(bool glass)
    {
        _glassOn = glass;
        _config.GlassMode = glass;
        TransparencyLevelHint = new[]
        {
            WindowTransparencyLevel.Mica,
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.None,
        };
        Background = Brushes.Transparent;

        if (_windowFrame != null)
            _windowFrame.Background = new SolidColorBrush(WindowSurfaceColor((byte)(glass ? 176 : 238)));
    }

    /// <summary>
    /// 样式集中在选择器里定义：控件挂 Classes="card" 即继承整套外观。
    /// </summary>
    private void BuildStyles()
    {
        var card = new Style(x => x.OfType<Border>().Class("card"));
        card.Setters.Add(new Setter(Border.BackgroundProperty, _cardBg));
        card.Setters.Add(new Setter(Border.BorderBrushProperty, _cardBorder));
        card.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1)));
        card.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(12)));
        card.Setters.Add(new Setter(Border.PaddingProperty, new Thickness(16, 14)));
        card.Setters.Add(new Setter(Border.MarginProperty, new Thickness(0, 0, 0, 12)));
        card.Setters.Add(new Setter(Border.BoxShadowProperty,
            BoxShadows.Parse(_dark ? "0 2 10 0 #30000000" : "0 2 8 0 #12000000")));
        Styles.Add(card);

        // 皮肤卡片悬停微动效：只对 .skinCard 生效，普通卡片不跟着缩放
        var cardHover = new Style(x => x.OfType<Border>().Class("skinCard").Class(":pointerover"));
        cardHover.Setters.Add(new Setter(Border.RenderTransformProperty,
            TransformOperations.Parse("scale(1.02)")));
        Styles.Add(cardHover);

        // 卡片内的输入类控件自动去框（后代选择器，不用逐个设置）
        var innerText = new Style(x => x.OfType<Border>().Class("card")
                                          .Descendant().OfType<TextBox>());
        innerText.Setters.Add(new Setter(TextBox.BackgroundProperty, Brushes.Transparent));
        innerText.Setters.Add(new Setter(TextBox.BorderThicknessProperty, new Thickness(0)));
        innerText.Setters.Add(new Setter(TextBox.MinHeightProperty, 26.0));

        var innerCombo = new Style(x => x.OfType<Border>().Class("card")
                                           .Descendant().OfType<ComboBox>());
        innerCombo.Setters.Add(new Setter(ComboBox.BackgroundProperty, Brushes.Transparent));
        innerCombo.Setters.Add(new Setter(ComboBox.BorderThicknessProperty, new Thickness(0)));

        Styles.Add(innerText);
        Styles.Add(innerCombo);

        // 按键行卡片：比 Group 卡片更浅、更紧凑，一页能放下更多条
        var keyrow = new Style(x => x.OfType<Border>().Class("keyrow"));
        keyrow.Setters.Add(new Setter(Border.BackgroundProperty, _keyRowBg));
        keyrow.Setters.Add(new Setter(Border.BorderBrushProperty, _cardBorder));
        keyrow.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1)));
        keyrow.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(10)));
        keyrow.Setters.Add(new Setter(Border.PaddingProperty, new Thickness(12, 10)));
        Styles.Add(keyrow);
    }

    /// <summary>左侧导航 + 右侧页面。页面按需构建一次，切换只换 Content。</summary>
    private Control BuildShell()
    {
        var pages = new (string Title, string Subtitle, Func<Control> Build)[]
        {
            ("皮肤", "选择角色装扮，也可以放入自己的 Spine 模型", BuildSkinPage),
            ("桌宠", "窗口层级、缩放、行为、动作与语音", BuildPetPage),
            ("按键", "全局快捷键与动作绑定", BuildKeyPage),
            ("关于", "版本、更新与开源信息", BuildAboutPage),
        };

        _pageHost = new TransitioningContentControl
        {
            PageTransition = new CrossFade { Duration = TimeSpan.FromMilliseconds(180) },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };

        _pageTitle = new TextBlock
        {
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            Foreground = _txtPrimary,
        };
        _pageSubtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = _txtSecondary,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var contentGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Margin = new Thickness(28, 24, 24, 20),
        };
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(_pageTitle);
        header.Children.Add(_pageSubtitle);
        contentGrid.Children.Add(header);

        _pageHost.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(_pageHost, 1);
        contentGrid.Children.Add(_pageHost);

        var nav = new StackPanel { Spacing = 4, Margin = new Thickness(0, 22, 0, 0) };
        _navEntries.Clear();
        for (int i = 0; i < pages.Length; i++)
        {
            int index = i;
            var icon = MakeNavIcon(i, _txtSecondary);
            var label = new TextBlock
            {
                Text = pages[i].Title,
                FontSize = 14,
                FontWeight = FontWeight.Medium,
                Foreground = _txtPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
            row.Children.Add(icon);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            var button = new Button
            {
                Content = row,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            button.Click += (_, __) => SelectPage(index);
            nav.Children.Add(button);

            _navEntries.Add(new NavEntry
            {
                Button = button,
                Label = label,
                Icon = icon,
                Page = pages[i].Build(),
                Title = pages[i].Title,
                Subtitle = pages[i].Subtitle,
            });
        }

        var logo = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(10),
            Background = _accentSoft,
            Child = BuildLogo(),
        };
        var brand = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock
        {
            Text = "NameDayMascot",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = _txtPrimary,
        });
        brand.Children.Add(new TextBlock
        {
            Text = "桌面命名日",
            FontSize = 11,
            Foreground = _txtSecondary,
        });
        var brandRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { logo, brand },
        };

        var footer = new StackPanel { Spacing = 4 };
        footer.Children.Add(new TextBlock
        {
            Text = "v" + UpdateChecker.CurrentVersion,
            FontSize = 11,
            Foreground = _txtSecondary,
        });
        footer.Children.Add(new TextBlock
        {
            Text = "外观跟随系统主题",
            FontSize = 11,
            Foreground = _txtSecondary,
        });

        var navGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(16, 18, 10, 16),
        };
        navGrid.Children.Add(brandRow);
        Grid.SetRow(nav, 1);
        navGrid.Children.Add(nav);
        Grid.SetRow(footer, 2);
        navGrid.Children.Add(footer);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("216,*") };
        body.Children.Add(navGrid);
        Grid.SetColumn(contentGrid, 1);
        body.Children.Add(contentGrid);

        _windowFrame = new Border
        {
            Child = body,
            Background = new SolidColorBrush(WindowSurfaceColor((byte)(_glassOn ? 176 : 238))),
            BorderBrush = _cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(10),
            ClipToBounds = true,
        };

        SelectPage(0);
        return _windowFrame;
    }

    private void SelectPage(int index)
    {
        if (index < 0 || index >= _navEntries.Count) return;
        var entry = _navEntries[index];

        if (_pageHost != null) _pageHost.Content = entry.Page;
        if (_pageTitle != null) _pageTitle.Text = entry.Title;
        if (_pageSubtitle != null) _pageSubtitle.Text = entry.Subtitle;

        for (int i = 0; i < _navEntries.Count; i++)
        {
            var n = _navEntries[i];
            bool selected = i == index;
            n.Button.Background = selected ? _accentSoft : Brushes.Transparent;
            n.Label.Foreground = selected ? _accent : _txtPrimary;
            n.Label.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Medium;
            n.Icon.Stroke = selected ? _accent : _txtSecondary;
        }
    }

    private static Control BuildLogo()
    {
        var bmp = AppIcons.LoadBitmap("app.png");
        if (bmp != null)
        {
            return new Image
            {
                Source = bmp,
                Width = 30,
                Height = 30,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        return new TextBlock
        {
            Text = "ND",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>用 Path 画线性图标，避免引入图标字体在非 Windows 上缺字。</summary>
    private static NavPath MakeNavIcon(int index, IBrush color)
    {
        string data = index switch
        {
            0 => "M4 5 H20 V19 H4 Z M8 9 A1.5 1.5 0 1 0 8.01 9 M16 9 A1.5 1.5 0 1 0 16.01 9 M8 14 C9.2 16 14.8 16 16 14",
            1 => "M3 5 H21 V19 H3 Z M3 9 H21",
            2 => "M3 7 H21 V17 H3 Z M7 11 H7.01 M11 11 H11.01 M15 11 H15.01 M7 14 H17",
            _ => "M12 3 A9 9 0 1 0 12.01 3 M12 10 V16 M12 7 V7.01",
        };

        return new NavPath
        {
            Data = Geometry.Parse(data),
            Stroke = color,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Fill = null,
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private sealed class NavEntry
    {
        public Button Button { get; init; } = null!;
        public TextBlock Label { get; init; } = null!;
        public NavPath Icon { get; init; } = null!;
        public Control Page { get; init; } = null!;
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
    }

    // —— 小构件 ——
    private Border Group(string title, Control inner)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            Foreground = _txtPrimary,
        });
        stack.Children.Add(inner);

        var border = new Border { Child = stack };
        border.Classes.Add("card");   // 外观全部来自 BuildStyles()
        return border;
    }

    private Control Row(string label, Control inner)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*") };
        g.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _txtPrimary,
        });
        Grid.SetColumn(inner, 1);
        g.Children.Add(inner);
        return g;
    }

    /// <summary>缩放值转百分比文本（0.15 → "15%"）。</summary>
    private static string FormatPercent(double scale)
        => Math.Round(scale * 100).ToString("0") + "%";

    /// <summary>秒数文本（20 → "20 秒"）。</summary>
    private static string FormatSeconds(double seconds)
        => Math.Round(seconds).ToString("0") + " 秒";

    /// <summary>
    /// 滑块。<paramref name="step"/> &gt; 0 时把值吸附到档位上：
    /// 拖动本来会得到 0.1533 这种脏值，界面显示"15%"但实际存 15.33%，
    /// 界面上写着 15% 就该真的是 15%。
    /// </summary>
    private static Control MakeSlider(double value, double min, double max, Action<double> onChanged,
                                     double step = 0)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = value };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty) return;

            double v = slider.Value;
            if (step > 0)
            {
                // 先吸附到档位，再把浮点残差削掉（0.30000000000000004 → 0.3）
                v = Math.Round(Math.Round(v / step) * step, 4);
            }
            onChanged(v);
        };
        return slider;
    }

    private Control MakeCheck(string label, bool value, Action<bool> onChanged, string? tip = null)
    {
        var texts = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        texts.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = _txtPrimary,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(tip))
        {
            texts.Children.Add(new TextBlock
            {
                Text = tip,
                FontSize = 11,
                Foreground = _txtSecondary,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440,
            });
        }

        var toggle = new ToggleSwitch
        {
            IsChecked = value,
            OnContent = null,
            OffContent = null,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleButton.IsCheckedProperty) onChanged(toggle.IsChecked == true);
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(texts);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);

        ToolTip.SetTip(grid, tip);
        ToolTip.SetShowDelay(grid, 400);
        return grid;
    }

    /// <summary>
    /// 皮肤切换后刷新界面：动画下拉（新旧角色的动画名不通用，旧列表会让用户选到不存在的动画）
    /// 和皮肤卡片的选中高亮。任何入口触发 SwitchSkin 都会走到这里，不会漏。
    /// </summary>
    public void RefreshAnimations()
    {
        var anims = new List<string>(_pet.AnimationNames);
        _suppressAnimChange = true;
        try
        {
            RefreshAnimBox(_idleBox, anims, _config.IdleAnimation, allowRandom: false);
            RefreshAnimBox(_clickBox, anims, _config.ClickAnimation, allowRandom: true);
        }
        finally
        {
            _suppressAnimChange = false;
        }

        RefreshSkinSelection();
        RebuildKeyRows();
    }

    /// <summary>
    /// 重建按键行。动作下拉的候选项来自当前皮肤的动画名，
    /// 换皮肤后旧名字全部失效，必须重建成新的（残留的旧动作会以红字标签保留，提示用户清理）。
    /// </summary>
    private void RebuildKeyRows()
    {
        if (_keyRows.Children.Count == 0) return;   // 按键页还没被打开过
        _keyRows.Children.Clear();
        foreach (var kb in _config.KeyBindings)
            _keyRows.Children.Add(BuildKeyRow(kb));
    }

    private static void RefreshAnimBox(ComboBox box, List<string> anims, string current, bool allowRandom = false)
    {
        var items = new List<string>();
        if (allowRandom) items.Add(RandomOption);
        items.Add(VoiceOption);
        items.AddRange(anims);

        box.ItemsSource = items;
        int currentIdx = current.StartsWith(VoicePrefix, StringComparison.Ordinal)
            ? items.IndexOf(VoiceOption)
            : items.IndexOf(current);
        int idx = (allowRandom && string.IsNullOrEmpty(current)) ? 0 : currentIdx;
        box.SelectedIndex = idx >= 0 ? idx : (items.Count > 0 ? 0 : -1);
    }

    /// <summary>动画下拉里代表「不指定，交给程序随机挑」的伪选项。</summary>
    private const string RandomOption = "(随机)";

    /// <summary>动画下拉里的伪选项：选它就让按键说一句台词（写入 @voice:random）。</summary>
    private const string VoiceOption = "(说句话)";
    private const string VoicePrefix = "@voice:";

    private Control MakeAnimBox(ComboBox box, List<string> anims, string current, Action<string> onChanged,
                                bool allowRandom = false)
    {
        var items = new List<string>();
        if (allowRandom) items.Add(RandomOption);
        items.Add(VoiceOption);                 // 按键也能绑「说句话」
        items.AddRange(anims);

        // 当前值若是语音前缀，回选到语音伪选项
        int currentIdx = current.StartsWith(VoicePrefix, StringComparison.Ordinal)
            ? items.IndexOf(VoiceOption)
            : items.IndexOf(current);

        _suppressAnimChange = true;
        try
        {
            box.ItemsSource = items;
            int idx = (allowRandom && string.IsNullOrEmpty(current)) ? 0 : currentIdx;
            box.SelectedIndex = idx >= 0 ? idx : (items.Count > 0 ? 0 : -1);
        }
        finally { _suppressAnimChange = false; }

        box.SelectionChanged += (_, __) =>
        {
            if (_suppressAnimChange) return;

            // 选「(随机)」= 把配置写回空字符串
            if (allowRandom && box.SelectedIndex == 0) { onChanged(""); return; }

            if (box.SelectedItem is string s)
            {
                if (s == VoiceOption) { onChanged(VoicePrefix + "random"); return; }
                if (s != RandomOption) onChanged(s);
            }
        };
        return box;
    }
}
