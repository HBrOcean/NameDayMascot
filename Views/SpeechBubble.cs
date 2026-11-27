using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace NameDayMascot.Views;

/// <summary>
/// 台词气泡：叠在角色上方的小提示条。
/// 显示几秒后自动收起；没有台词时保持隐藏，不占位置。
/// </summary>
public sealed class SpeechBubble : Border
{
    private readonly TextBlock _text;
    private readonly DispatcherTimer _timer;
    private bool _enabled = true;

    public SpeechBubble()
    {
        _text = new TextBlock
        {
            FontSize = 12,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 260,
            LineHeight = 18,
        };

        Background = new SolidColorBrush(Color.FromArgb(220, 24, 24, 30));
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(10, 6);
        Child = _text;

        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        Margin = new Thickness(0, 6, 0, 0);
        IsVisible = false;
        IsHitTestVisible = false;   // 气泡不挡鼠标，点击仍落到角色身上

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _timer.Tick += (_, __) =>
        {
            _timer.Stop();
            IsVisible = false;
        };
    }

    /// <summary>是否允许显示台词气泡。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                _timer.Stop();
                IsVisible = false;
            }
        }
    }

    /// <summary>
    /// 气泡可用宽度（DIP）。由窗口在每次 resize 时喂进来，
    /// 不再写死 —— 缩放调到 50% 时窗口只有两百多，固定 260 会被窗口边缘裁掉。
    /// </summary>
    public void SetAvailableWidth(double windowWidth)
    {
        // 左右各留 8，别贴着窗口边缘
        double w = Math.Max(80, windowWidth - 16);
        if (double.IsNaN(w) || double.IsInfinity(w)) return;
        _text.MaxWidth = w;
    }

    /// <summary>显示一句话；传空串则什么都不做（保持当前状态）。</summary>
    public void Show(string line)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(line)) return;

        _text.Text = line;
        IsVisible = true;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>立即收起（换皮肤、隐藏窗口时调用）。</summary>
    public void HideNow()
    {
        _timer.Stop();
        IsVisible = false;
    }
}
