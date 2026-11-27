using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using NameDayMascot.Config;
using NameDayMascot.Rendering;
using NameDayMascot.Services;

namespace NameDayMascot.Views;

/// <summary>
/// 桌宠主窗口：透明无边框、置顶、可拖动；单击触发动作，播完自动回待机。
/// </summary>
public class PetWindow : Window
{
    private readonly AppConfig _config;
    private PetRenderControl _pet;
    private SkeletonModel _model;

    // 拖动/点击判定
    private bool _pressed;
    private bool _dragged;
    // 按下点记录为「屏幕绝对坐标」（物理像素）。
    // 由 窗口位置 + 窗口内相对坐标×缩放 合成：窗口移动时两项变化互相抵消，
    // 结果恒等于鼠标真实屏幕位置，因此不会形成
    // 「窗口移动 → 相对坐标反向变化 → 再移动」的负反馈（表现为窗口在两点间闪烁）。
    private double _pressScreenX, _pressScreenY;
    private PixelPoint _pressWindowPos;
    private const double DragThreshold = 4.0; // DIP

    // 单击随机动作用
    private readonly Random _rng = new();
    private string _lastRandom = "";

    /// <summary>
    /// 「状态型」动画：点了也不该重复播放的东西。
    /// idle 是等待状态、born 是入场、sleep 睡过去、die 躺下不起来。
    /// </summary>
    private static readonly string[] NotClickable = { "idle", "born", "sleep", "die", "posture" };

    /// <summary>定时随机动作。间隔可配，任何一次动作播放都会让它重新计时。</summary>
    private readonly DispatcherTimer _autoTimer = new();

    /// <summary>窗口尺寸跟随动作幅度的轮询计时器（50ms，比渲染帧率低，减少 layout 次数）。</summary>
    private readonly DispatcherTimer _sizeTimer = new();

    /// <summary>语音播放器（Ogg Vorbis → PCM → 声卡，全程不重编码）。</summary>
    private readonly VoiceService _voice = new();

    /// <summary>定时语音：到点随机说一句。</summary>
    private readonly DispatcherTimer _voiceTimer = new();

    /// <summary>当前皮肤的角色 ID，语音目录按它定位。</summary>
    private string _characterId;

    /// <summary>角色 + 台词气泡的容器（气泡浮在角色上方）。</summary>
    private readonly Grid _stage = new();
    private readonly SpeechBubble _bubble = new();

    public event Action? SettingsRequested;

    public PetWindow(AppConfig config, SkeletonModel model, string characterId = "")
    {
        _config = config;
        _model = model;
        _characterId = characterId ?? "";
        _pet = new PetRenderControl(model)
        {
            Scale = config.Scale,
            Bobbing = config.Bobbing,
            Flip = config.Flip,
            DynamicView = config.DynamicSize,
        };

        // 窗口图标（角色大头照）
        Icon = AppIcons.Load("app.png");

        // 透明、无边框、置顶、不占任务栏
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = config.ZOrder == "top";
        ShowInTaskbar = config.ShowInTaskbar;
        CanResize = false;

        _stage.Children.Add(_pet);
        _stage.Children.Add(_bubble);
        Content = _stage;
        _pet.ContextMenu = BuildContextMenu();

        _voice.Speaking += OnVoiceSpeaking;   // 说话时弹台词气泡

        ApplySize();
        LogSize("启动");
        ApplyAutoPlay();
        ApplyDynamicSize();
        ApplyVoice();
        _bubble.Enabled = config.VoiceShowLine;

        if (config.HasSavedPosition)
        {
            Position = new PixelPoint((int)config.WindowX, (int)config.WindowY);

            // 副屏被拔掉、分辨率变了、缩放改过 —— 保存的坐标可能已经指向屏幕外，
            // 表现就是"进程在跑但看不见"，而且所有入口都点不到。先救回来。
            if (!EnsureOnScreen()) PlaceAtBottomRight();
        }
        else
            PlaceAtBottomRight();

        // 事件
        _pet.PointerPressed += OnPointerPressed;
        _pet.PointerMoved += OnPointerMoved;
        _pet.PointerReleased += OnPointerReleased;
        PositionChanged += (_, __) => SavePosition();

        // 鼠标穿透 / 置底 需要原生窗口句柄，窗口创建完成后才能应用
        Opened += (_, __) =>
        {
            if (_config.MouseThrough) WindowEffects.SetMouseThrough(this, true);
            if (_config.ZOrder == "bottom") WindowEffects.SetBottom(this);
        };

        // 启动入场：先播 born，再回默认待机
        PlayIntro();
    }

    private void ApplySize()
    {
        var s = _pet.DesiredPetSize;
        _pet.Width = s.Width;
        _pet.Height = s.Height;
        Width = s.Width;
        Height = s.Height;
        _bubble.SetAvailableWidth(s.Width);   // 气泡跟着窗口宽走，缩放变小也不会被裁
    }

    /// <summary>
    /// 改尺寸的同时保持「底边中点」不动。
    ///
    /// 渲染把脚底钉在窗口下沿上方的固定距离，所以只要底边不移动，
    /// 角色在屏幕上就站得稳稳的。换皮肤（各模型包围盒高度不同）、
    /// 拉动缩放滑块都会用到它 —— 之前的偏移就是「左上角固定」造成的：
    /// 窗口变高，脚跟着往下跑半个高度。
    /// </summary>
    private void ApplySizeKeepingBottom()
    {
        var s = _pet.DesiredPetSize;

        // 首次布局完成前 Position/Width 还是 NaN，直接量尺寸即可。
        if (double.IsNaN(Width) || double.IsNaN(Height)) { ApplySize(); return; }

        // 和「窗口随动作自适应」走同一条路径，保证两处锚定方式永远一致
        ResizeKeepingAnchor(s.Width, s.Height);
    }

    /// <summary>
    /// 把当前尺寸写进日志。只在启动和换皮肤时调 ——
    /// 放进 ApplySize 会在拖缩放滑块时每 1% 刷一条，把日志撑爆。
    /// </summary>
    private void LogSize(string tag)
    {
        var b = _model.Bounds;
        var s = _pet.DesiredPetSize;
        Logger.Log($"[Size] {tag} 包围盒 {b.MaxX - b.MinX:0}×{b.MaxY - b.MinY:0}"
                 + $"（x {b.MinX:0}..{b.MaxX:0}, y {b.MinY:0}..{b.MaxY:0}）"
                 + $" 锚点 ({_model.AnchorX:0},{_model.AnchorY:0})"
                 + $" → 窗口 {s.Width:0}×{s.Height:0}（缩放 {_config.Scale:P0}）");
    }

    /// <summary>把配置里的定时动作参数应用到计时器上。</summary>
    private void ApplyAutoPlay()
    {
        // 夹到合理范围：太小像抽搐，太大等于没有
        double sec = Math.Clamp(_config.AutoPlayIntervalSeconds, 5, 180);
        _autoTimer.Interval = TimeSpan.FromSeconds(sec);

        // 先减后加，保证只有一个 handler（设置页反复改间隔时会重复调用）
        _autoTimer.Tick -= OnAutoPlayTick;

        if (_config.AutoPlay)
        {
            _autoTimer.Tick += OnAutoPlayTick;
            ResetAutoPlayClock();
        }
        else
        {
            _autoTimer.Stop();
        }
    }

    /// <summary>重新开始计时。DispatcherTimer 没有 Reset，Stop + Start 效果等价。</summary>
    private void ResetAutoPlayClock()
    {
        if (!_config.AutoPlay) return;
        _autoTimer.Stop();
        _autoTimer.Start();
    }

    private void OnAutoPlayTick(object? sender, EventArgs e)
    {
        // 被托盘「隐藏桌宠」藏起来了 → 不该继续在后台播动作
        if (!IsVisible) return;

        // 正在拖动：别在用户手上抢戏
        if (_pressed) return;

        // 上一个动作还没播完 → 这一轮跳过，等下一个周期
        if (_config.LockOnAction && _model.IsActionPlaying) return;

        // 定时动作走「纯随机」：忽略「点击动作」配置。
        // 它叫"定时随机动作"，如果跟着点击动作走，就等于每 20 秒重播同一个动作。
        PlayRandomAction(useConfigured: false);
        // 成功播放时 PlayAction 内部已经把计时器归零（从这一刻起重新算 20 秒）；
        // 走到这里其实没播（比如被动作锁定拒了）就什么都不做，下一个周期照常到点。
    }

    /// <summary>开/关定时随机动作（设置面板实时调用）。</summary>
    public void SetAutoPlay(bool on)
    {
        _config.AutoPlay = on;
        ApplyAutoPlay();
        Logger.Log($"[AutoPlay] {(on ? "开启" : "关闭")}，间隔 {_config.AutoPlayIntervalSeconds:0} 秒");
    }

    /// <summary>调整定时动作间隔（秒）。</summary>
    public void SetAutoPlayInterval(double seconds)
    {
        _config.AutoPlayIntervalSeconds = Math.Clamp(seconds, 5, 180);
        ApplyAutoPlay();
    }

    // ==================== 语音 ====================

    /// <summary>
    /// 把配置里的语音参数应用到播放器和定时器上。
    /// 换皮肤、改语言、改开关、改间隔都走这里，保证只有一份真相。
    /// </summary>
    private void ApplyVoice()
    {
        _voice.Enabled = _config.VoiceEnabled;
        _voice.Language = string.IsNullOrWhiteSpace(_config.VoiceLanguage) ? "en" : _config.VoiceLanguage;
        _voice.Volume = (float)Math.Clamp(_config.VoiceVolume, 0.0, 1.0);
        _voice.CharacterId = _characterId;

        _voiceTimer.Tick -= OnVoiceTick;

        double sec = Math.Clamp(_config.VoiceIntervalSeconds, 10, 3600);
        _voiceTimer.Interval = TimeSpan.FromSeconds(sec);

        if (_config.VoiceEnabled && _config.VoiceAutoPlay)
        {
            _voiceTimer.Tick += OnVoiceTick;
            _voiceTimer.Stop();
            _voiceTimer.Start();
            Logger.Log($"[Voice] 定时语音开启：间隔 {sec:0} 秒，语言 {_voice.Language}，"
                      + $"本皮肤可用 {_voice.AvailableCount} 条");
        }
        else
        {
            _voiceTimer.Stop();
        }
    }

    private void OnVoiceTick(object? sender, EventArgs e)
    {
        // 窗口隐藏时、或用户正在拖动时都不说话 —— 免得手上忙着还被 narrator 打扰
        if (!IsVisible || _pressed) return;

        // 正在说就跳过这一轮：自言自语没必要硬打断自己
        if (_voice.IsPlaying) return;

        // 定时语音走日常池：战斗台词留给动作触发，不然自言自语全是技能喊话
        _voice.PlayRandom(VoiceKind.Daily);
    }

    /// <summary>
    /// 重新开始语音计时。任何一次手动说话都调用它，
    /// 避免"刚点完角色说了一句，两秒后定时器又催一句"。
    /// </summary>
    private void ResetVoiceClock()
    {
        if (!_config.VoiceEnabled || !_config.VoiceAutoPlay) return;
        _voiceTimer.Stop();
        _voiceTimer.Start();
    }

    /// <summary>语音播放时收到台词文本，交给气泡显示。</summary>
    private void OnVoiceSpeaking(string line)
    {
        if (!_config.VoiceShowLine) return;
        _bubble.Show(line);
    }

    /// <summary>开/关台词气泡。</summary>
    public void SetVoiceShowLine(bool on)
    {
        _config.VoiceShowLine = on;
        _bubble.Enabled = on;
        if (!on) _bubble.HideNow();
    }

    /// <summary>设置面板：重新扫描语音素材（下载新语音后不必重启）。</summary>
    public void RescanVoice()
    {
        VoiceCatalog.Invalidate();
        ApplyVoice();
        Logger.Log($"[Voice] 重新扫描完成，本皮肤 {_voice.Language} 可用 {_voice.AvailableCount} 条");
    }

    /// <summary>设置面板：语音总开关。</summary>
    public void SetVoiceEnabled(bool on)
    {
        _config.VoiceEnabled = on;
        if (!on) _voice.Stop();
        ApplyVoice();
        Logger.Log($"[Voice] 语音总开关 {(on ? "开启" : "关闭")}");
    }

    /// <summary>设置面板：语言（en/zh/jp/kr）。</summary>
    public void SetVoiceLanguage(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return;
        _config.VoiceLanguage = lang;
        _voice.Stop();              // 换语言立刻掐掉正在说的那句，避免串味
        ApplyVoice();
    }

    /// <summary>设置面板：音量 0~1（实时生效，不重启播放器）。</summary>
    public void SetVoiceVolume(double volume)
    {
        _config.VoiceVolume = Math.Clamp(volume, 0.0, 1.0);
        _voice.Volume = (float)_config.VoiceVolume;
    }

    /// <summary>设置面板：定时语音开关。</summary>
    public void SetVoiceAutoPlay(bool on)
    {
        _config.VoiceAutoPlay = on;
        ApplyVoice();
        Logger.Log($"[Voice] 定时语音 {(on ? "开启" : "关闭")}");
    }

    /// <summary>设置面板：定时语音间隔（秒）。</summary>
    public void SetVoiceInterval(double seconds)
    {
        _config.VoiceIntervalSeconds = Math.Clamp(seconds, 10, 3600);
        ApplyVoice();
    }

    /// <summary>设置面板：点击时是否说话。</summary>
    public void SetVoiceOnClick(bool on) => _config.VoiceOnClick = on;

    /// <summary>设置面板：播动作时是否说话。</summary>
    public void SetVoiceOnAction(bool on) => _config.VoiceOnAction = on;

    /// <summary>试听：立刻随机说一句（忽略定时器的节奏，但尊重总开关）。</summary>
    public void SpeakNow() => _voice.PlayRandom();

    /// <summary>
    /// 按键绑定用：说一句。kindText 支持 random / daily / battle。
    /// </summary>
    public void SpeakByKey(string kindText)
    {
        VoiceKind kind = kindText switch
        {
            "daily" => VoiceKind.Daily,
            "battle" => VoiceKind.Battle,
            _ => VoiceKind.Any,
        };
        // 按键说话也算一次手动交互，重置定时语音节奏
        _voice.PlayRandom(kind);
        ResetVoiceClock();
    }

    /// <summary>当前皮肤在该语言下的语音条数，供设置面板提示。</summary>
    public int VoiceAvailableCount => _voice.AvailableCount;

    /// <summary>立刻停止说话（换皮肤、隐藏、退出时用）。</summary>
    public void StopVoice() => _voice.Stop();

    /// <summary>应用「窗口随动作自适应」的开关状态。</summary>
    private void ApplyDynamicSize()
    {
        _sizeTimer.Tick -= OnSizeTick;

        if (_config.DynamicSize)
        {
            _pet.DynamicView = true;
            _sizeTimer.Interval = TimeSpan.FromMilliseconds(33);
            _sizeTimer.Tick += OnSizeTick;
            _sizeTimer.Start();
        }
        else
        {
            _pet.DynamicView = false;
            _pet.ResetView();          // 视框立刻回到静态包围盒
            _sizeTimer.Stop();
            ResizeKeepingAnchor(_pet.DesiredPetSize.Width, _pet.DesiredPetSize.Height);
        }
    }

    /// <summary>设置面板调用：实时开关窗口自适应。</summary>
    public void SetDynamicSize(bool on)
    {
        _config.DynamicSize = on;
        ApplyDynamicSize();
        Logger.Log($"[Size] 窗口随动作自适应：{(on ? "开启" : "关闭")}");
    }

    private void OnSizeTick(object? sender, EventArgs e)
    {
        if (_pressed) return;      // 拖动过程中改尺寸会和人抢，手感会抖
        if (!IsVisible) return;

        var s = _pet.DesiredPetSize;

        // 小于 2 DIP 的变化不动窗口，避免一直在 resize
        if (Math.Abs(s.Width - Width) < 2 && Math.Abs(s.Height - Height) < 2) return;

        ResizeKeepingAnchor(s.Width, s.Height);
    }

    /// <summary>
    /// 按新尺寸调整窗口，保持「底边中点」在屏幕上不动。
    ///
    /// 渲染时脚底钉在窗口下沿上方固定距离，所以底边不动就等于脚不动 ——
    /// 窗口只朝头顶方向长高，角色看起来是「从脚下长大」。
    /// 早先用窗口中心锚定，是因为当时角色画在窗口几何中心；
    /// 现在锚点换成了脚底，中心锚定会让脚随高度变化上下滑 ΔH/2。
    /// </summary>
    private void ResizeKeepingAnchor(double w, double h)
    {
        if (double.IsNaN(w) || double.IsNaN(h) || w < 1 || h < 1) return;
        if (double.IsNaN(Width) || double.IsNaN(Height)) return;   // 首次布局完成前

        double sc = RenderScaling > 0 ? RenderScaling : 1.0;

        int oldPxW = (int)Math.Ceiling(Width * sc);
        int oldPxH = (int)Math.Ceiling(Height * sc);
        int newPxW = (int)Math.Ceiling(w * sc);
        int newPxH = (int)Math.Ceiling(h * sc);
        if (newPxW < 1 || newPxH < 1) return;

        // 锚点取「底边中点」而不是窗口中心：
        // 渲染时角色的脚钉在窗口下沿固定距离处，只要底边在屏幕上不动，
        // 窗口因为动作长高长宽时，脚就绝对不动（中心锚点会让脚上下滑一半高度）。
        int anchorX = Position.X + oldPxW / 2;
        int anchorY = Position.Y + oldPxH;

        Width = w;
        Height = h;
        _pet.Width = w;
        _pet.Height = h;
        _bubble.SetAvailableWidth(w);   // 气泡宽度跟着窗口走

        // 强制同步跑一遍布局，让 _pet.Bounds 立刻变成新尺寸。
        //
        // 缺了这一步就会出现「一两帧偏移」：窗口和 Position 已经按新尺寸改好，
        // 但 RenderFrame 读到的 Bounds 还是旧值 —— canvas 的脚底线按旧高度算，
        // 窗口却已按新高度移位，角色整体偏出去 ΔH/2，等下一帧布局完成才弹回来。
        // 换肤、动作膨胀连续 resize 时，这种滞后帧会连成一片，看着就是「一直往左上飘」。
        UpdateLayout();

        Position = new PixelPoint(anchorX - newPxW / 2, anchorY - newPxH);

        // 这里刻意**不**做屏幕钳制：
        // 视框收缩是渐进的，每 33ms clamp 一次等于把窗口位置一格一格往回推，
        // 表现为"振动/拖影"。窗口边界可能短暂伸出屏幕，但它是透明的，看不见。
    }

    /// <summary>
    /// 确认窗口至少有一部分落在某个屏幕的工作区里。
    /// 拔掉副屏后，保存的坐标可能指向一片不存在的区域，窗口就变成"存在但看不见"。
    /// </summary>
    private bool EnsureOnScreen()
    {
        try
        {
            double sc = RenderScaling > 0 ? RenderScaling : 1.0;
            int w = Math.Max(1, (int)Math.Ceiling(Width * sc));
            int h = Math.Max(1, (int)Math.Ceiling(Height * sc));

            var mine = new PixelRect(Position.X, Position.Y, w, h);

            foreach (var screen in Screens.All)
            {
                var wa = screen.WorkingArea;

                // 手算交集，不依赖 PixelRect.Intersect 的具体行为
                int ix0 = Math.Max(wa.X, mine.X);
                int iy0 = Math.Max(wa.Y, mine.Y);
                int ix1 = Math.Min(wa.Right, mine.Right);
                int iy1 = Math.Min(wa.Bottom, mine.Bottom);
                int iw = ix1 - ix0, ih = iy1 - iy0;
                int area = (iw > 0 && ih > 0) ? iw * ih : 0;

                // 只要有 1 个像素露在某个工作区里就算「还在屏幕上」。
                // 允许把宠物拖到屏幕外（只露出一条边也不管它），
                // 只有完全看不见（换过显示器/拔掉副屏导致坐标彻底失效）才救回。
                if (area > 0) return true;
            }

            Logger.Log($"[Window] 记忆位置 ({Position.X},{Position.Y}) 不在任何屏幕内，重新定位");
            return false;
        }
        catch
        {
            // 屏幕信息拿不到就别乱动，保持原样
            return true;
        }
    }

    /// <summary>把窗口重置到主屏右下角（位置出问题时的自救入口）。</summary>
    public void ResetPosition()
    {
        PlaceAtBottomRight();
        SavePosition();
        Logger.Log("[Window] 位置已重置到主屏右下角");
    }

    /// <summary>首次启动：贴到主屏右下角（WorkingArea 已排除任务栏，边距 24px）。</summary>
    private void PlaceAtBottomRight(int margin = 24)
    {
        try
        {
            var screen = Screens.Primary
                         ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
            if (screen == null)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                return;
            }

            var wa = screen.WorkingArea;                              // 物理像素
            double sc = screen.Scaling > 0 ? screen.Scaling : 1.0;     // DIP → 物理像素
            int w = (int)Math.Ceiling(Width * sc);
            int h = (int)Math.Ceiling(Height * sc);

            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(wa.Right - w - margin, wa.Bottom - h - margin);
        }
        catch
        {
            // Screens 在窗口尚未挂到平台时可能不可用，退回居中，不影响启动
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>拖动结束后吸附到最近的屏幕边缘（阈值 24 物理像素）。</summary>
    private void SnapToEdge(int threshold = 24)
    {
        try
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen == null) return;

            var wa = screen.WorkingArea;
            double sc = RenderScaling > 0 ? RenderScaling : 1.0;
            int w = (int)Math.Ceiling(Width * sc);
            int h = (int)Math.Ceiling(Height * sc);

            int x = Position.X, y = Position.Y;
            if (Math.Abs(x - wa.X) <= threshold) x = wa.X;
            else if (Math.Abs(wa.Right - (x + w)) <= threshold) x = wa.Right - w;

            if (Math.Abs(y - wa.Y) <= threshold) y = wa.Y;
            else if (Math.Abs(wa.Bottom - (y + h)) <= threshold) y = wa.Bottom - h;

            if (x != Position.X || y != Position.Y) Position = new PixelPoint(x, y);
        }
        catch { /* 屏幕信息不可用时忽略 */ }
    }

    public void SetScale(double scale)
    {
        _config.Scale = scale;
        _pet.Scale = scale;

        // 保持底边中点：脚底钉在原地，角色以「脚」为基准放大缩小。
        //
        // 之前这里用 ResizeKeepingAnchor（窗口中心）+ 屏幕钳制，两个动作互相抵消，
        // 表现为"缩放时角色偏移"。现在渲染锚点已经是脚底了，用底边锚定才是同一套语义；
        // 屏幕钳制也早就删掉，不会再互相抵消。
        ApplySizeKeepingBottom();
    }

    /// <summary>设置窗口层级：top = 始终最上 / bottom = 始终最下 / free = 自由跟随普通窗口。</summary>
    public void SetZOrder(string zorder)
    {
        zorder = (zorder ?? "").Trim().ToLowerInvariant();
        if (zorder != "top" && zorder != "bottom" && zorder != "free") zorder = "top";

        _config.ZOrder = zorder;
        _config.Topmost = zorder == "top";   // 同步旧字段，避免配置里两处打架

        switch (zorder)
        {
            case "top":
                Topmost = true;
                break;
            case "bottom":
                Topmost = false;
                WindowEffects.SetBottom(this);
                break;
            default:
                Topmost = false;   // free：跟随普通窗口
                break;
        }

        Logger.Log($"[Window] 层级 = {zorder}");
    }

    /// <summary>控制渲染循环开关（窗口隐藏时应关闭，避免空跑占 CPU）。</summary>
    public void SetRenderRunning(bool running)
    {
        _pet.Running = running;

        if (!running)
        {
            _bubble.HideNow();     // 隐藏桌宠时别留一句话悬浮着
            _voice.Stop();         // 收起来就别再说了
            _voiceTimer.Stop();    // 顺便停表，别让它每 N 秒空转一次
        }
        else if (_config.VoiceEnabled && _config.VoiceAutoPlay)
        {
            _voiceTimer.Stop();
            _voiceTimer.Start();   // 重新显示时接着算
        }
    }

    /// <summary>切换到另一套皮肤：重建渲染控件，保留缩放、位置与置顶。</summary>
    public void SetModel(SkeletonModel model, string characterId = "")
    {
        // 换皮肤先闭嘴：旧角色的话不该挂在新角色身上
        _voice.Stop();
        _characterId = characterId ?? "";
        _voice.CharacterId = _characterId;

        var oldPet = _pet;
        oldPet.PointerPressed -= OnPointerPressed;
        oldPet.PointerMoved -= OnPointerMoved;
        oldPet.PointerReleased -= OnPointerReleased;

        _model = model;
        _pet = new PetRenderControl(model)
        {
            Scale = _config.Scale,
            Bobbing = _config.Bobbing,
            Flip = _config.Flip,
            DynamicView = _config.DynamicSize,
        };
        _pet.PointerPressed += OnPointerPressed;
        _pet.PointerMoved += OnPointerMoved;
        _pet.PointerReleased += OnPointerReleased;

        // Grid 里第 0 个是角色，换成新的；气泡留在上层不动，并收起旧台词
        _stage.Children[0] = _pet;
        _bubble.HideNow();
        _pet.ContextMenu = BuildContextMenu();   // 换皮肤后动画名变了，菜单要重建

        oldPet.Dispose();

        // 尺寸和位置调好之前不要渲染。
        // 否则中间那一两帧会用「旧窗口尺寸 + 新模型」画出来 ——
        // 画布大小没变、窗口却要按新尺寸重排，看起来就是换肤瞬间角色猛跳一下。
        _pet.Running = false;

        // 换皮肤时窗口尺寸会变（不同模型的包围盒高度不同）。
        // 用「底边中点」锚定：脚底在屏幕上原地不动，只从头顶往上长，
        // 这样几套皮肤切来切去，角色不会上下左右跳。
        ApplySizeKeepingBottom();
        LogSize("换皮肤");

        _pet.Running = IsVisible;   // 隐藏状态下切换皮肤时不应开始渲染
        PlayIntro(withBorn: false); // 换肤不播 born：那是入场动画，会飞出画面再飞回来

        // 新皮肤的语音目录与条数都变了，定时器和可用条数要重算
        ApplyVoice();
    }

    /// <summary>任务栏图标开关（立即生效）。</summary>
    public void SetShowInTaskbar(bool show)
    {
        _config.ShowInTaskbar = show;
        ShowInTaskbar = show;
    }

    /// <summary>禁止拖动：锁定位置，但单击仍可触发动作。</summary>
    public void SetLockPosition(bool locked) => _config.LockPosition = locked;

    /// <summary>鼠标穿透：点击落到下层窗口（仅 Windows 生效，其他平台记录日志后忽略）。</summary>
    public void SetMouseThrough(bool through)
    {
        _config.MouseThrough = through;
        WindowEffects.SetMouseThrough(this, through);
    }

    /// <summary>上下浮动开关。</summary>
    public void SetBobbing(bool on)
    {
        _config.Bobbing = on;
        _pet.Bobbing = on;
    }

    /// <summary>水平翻转开关。</summary>
    public void SetFlip(bool on)
    {
        _config.Flip = on;
        _pet.Flip = on;
    }

    public IReadOnlyList<string> AnimationNames => _model.AnimationNames;

    public void PlayIdle()
    {
        string idle = PickIdle();
        _model.SetAnimation(0, idle, true);
    }

    /// <summary>入场：先完整播一遍 born，播完接默认待机；没有 born 就直接待机。</summary>
    /// <summary>
    /// 入场：有 born 就播 born，播完接回待机。
    ///
    /// 换皮肤要传 withBorn: false —— born 绝大多数是「从画面外飞入 / 从地面升起」，
    /// 放在换肤流程里看起来就是角色突然跑偏再飞回来，很容易被当成位置错乱。
    /// </summary>
    public void PlayIntro(bool withBorn = true)
    {
        string idle = PickIdle();
        if (string.IsNullOrEmpty(idle)) return;

        if (withBorn && _model.HasAnimation("born"))
        {
            _model.SetAnimation(0, "born", false);
            _model.AddAnimation(0, idle, true, 0f);   // born 结束后立刻接待机
        }
        else
        {
            _model.SetAnimation(0, idle, true);
        }
    }

    /// <summary>播放一次性动作，播完自动回到待机。动作锁定时期间忽略新的动作请求。</summary>
    public void PlayAction(string name)
    {
        if (string.IsNullOrEmpty(name) || !_model.HasAnimation(name)) return;

        // 动作锁定：当前一次性动作还没播完 → 拒绝新请求，保证动作完整播完
        if (_config.LockOnAction && _model.IsActionPlaying)
        {
            Logger.Log($"[Action] 动作锁定中，忽略 {name}（可在设置里关闭「动作锁定」）");
            return;
        }

        // 任何一次动作（点击/快捷键/托盘/右键/定时）都让定时器重新计时，
        // 否则"刚点完一个，两秒后定时器又催一个"，看起来像抽风
        ResetAutoPlayClock();
        ResetVoiceClock();

        string idle = PickIdle();
        _model.SetAnimation(0, name, false);
        _model.AddAnimation(0, idle, true, 0f);

        // 播动作时顺带说一句（默认关）。待机/睡觉/躺下这类状态动作不唠叨。
        // 技能/特殊动作说战斗台词（fightingvoc），其余说日常台词（mainvoc）。
        if (_config.VoiceOnAction && Array.IndexOf(NotClickable, name) < 0)
        {
            bool combat = name.Contains("skill", StringComparison.OrdinalIgnoreCase)
                          || name.Contains("unique", StringComparison.OrdinalIgnoreCase)
                          || name.Contains("attack", StringComparison.OrdinalIgnoreCase);
            _voice.PlayRandom(combat ? VoiceKind.Battle : VoiceKind.Daily);
        }
    }

    /// <summary>
    /// 播放一个动作。
    ///
    /// <paramref name="useConfigured"/> = true：先看「点击动作」配置，没配才随机（点击走这条）。
    /// = false：完全忽略配置，纯随机（定时动作走这条 —— 它叫"定时随机"，就不该被点击动作绑住）。
    /// </summary>
    public void PlayRandomAction(bool useConfigured = true)
    {
        // 1) 用户明确指定了点击动作 → 尊重配置（仅点击场合）
        if (useConfigured)
        {
            string cfg = _config.ClickAnimation;
            if (!string.IsNullOrEmpty(cfg) && _model.HasAnimation(cfg))
            {
                Logger.Log($"[Action] 使用固定的点击动作 {cfg}");
                PlayAction(cfg);
                return;
            }
        }

        // 2) 没指定 → 从可点动作里随机挑（排除待机/入场/睡眠这类状态型动画）
        var all = _model.AnimationNames;
        var pool = new List<string>();
        foreach (string name in all)
        {
            bool excluded = false;
            foreach (string no in NotClickable)
            {
                if (string.Equals(name, no, StringComparison.OrdinalIgnoreCase)) { excluded = true; break; }
            }
            if (!excluded) pool.Add(name);
        }

        // 全都排除了（极端情况）→ 退回全集
        if (pool.Count == 0) pool.AddRange(all);
        if (pool.Count == 0) return;

        int idx = _rng.Next(pool.Count);
        // 只有两个及以上候选时才需要避重
        if (pool.Count > 1 && string.Equals(pool[idx], _lastRandom, StringComparison.Ordinal))
        {
            idx = (idx + 1 + _rng.Next(pool.Count - 1)) % pool.Count;
        }

        _lastRandom = pool[idx];
        Logger.Log($"[Action] {(useConfigured ? "点击" : "定时")}随机选中 {_lastRandom}"
                 + $"（候选 {pool.Count} 个：{string.Join("/", pool)}）");
        PlayAction(_lastRandom);
    }

    private string PickIdle()
    {
        // 1) 配置指定且该动画存在 → 用配置的
        if (!string.IsNullOrEmpty(_config.IdleAnimation) && _model.HasAnimation(_config.IdleAnimation))
            return _config.IdleAnimation;

        // 2) 未指定（老配置里是空字符串）→ 优先 idle
        if (_model.HasAnimation("idle")) return "idle";

        // 3) 实在没有 → 退回第一个动画
        var all = _model.AnimationNames;
        return all.Count > 0 ? all[0] : "";
    }

    /// <summary>
    /// 桌宠右键菜单。之前右键完全没反应，想换皮肤或退出只能去摸托盘图标，
    /// 而托盘图标经常被系统折叠进"隐藏的图标"里，等于没有入口。
    /// </summary>
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var miSettings = new MenuItem { Header = "设置…" };
        miSettings.Click += (_, __) => SettingsRequested?.Invoke();
        menu.Items.Add(miSettings);

        // 播放动作子菜单
        var anims = _model.AnimationNames;
        if (anims.Count > 0)
        {
            var miPlay = new MenuItem { Header = "播放动作" };
            var items = new List<MenuItem>();
            foreach (string name in anims)
            {
                string captured = name;                  // 闭包捕获，别用循环变量
                var it = new MenuItem { Header = name };
                it.Click += (_, __) => PlayAction(captured);
                items.Add(it);
            }
            miPlay.ItemsSource = items;
            menu.Items.Add(miPlay);
        }

        menu.Items.Add(new Separator());

        var miReset = new MenuItem { Header = "重置位置（回主屏右下角）" };
        miReset.Click += (_, __) => ResetPosition();
        menu.Items.Add(miReset);

        var miHide = new MenuItem { Header = "隐藏桌宠" };
        miHide.Click += (_, __) =>
        {
            SetRenderRunning(false);   // 隐藏时停掉 30fps 空跑
            Hide();
        };
        menu.Items.Add(miHide);

        var miQuit = new MenuItem { Header = "退出" };
        miQuit.Click += (_, __) =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        menu.Items.Add(miQuit);

        return menu;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_config.Clickable) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        _pressed = true;
        _dragged = false;
        _pressWindowPos = Position;

        double sc = RenderScaling > 0 ? RenderScaling : 1.0;
        var rel = e.GetPosition(this);
        _pressScreenX = Position.X + rel.X * sc;
        _pressScreenY = Position.Y + rel.Y * sc;
        e.Pointer.Capture(_pet);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed) return;

        // 禁止拖动：窗口位置不动，但仍保留"单击触发动作"的判定
        if (_config.LockPosition) return;

        // 合成出鼠标当前屏幕绝对坐标（与按下点同一坐标系）
        double sc = RenderScaling > 0 ? RenderScaling : 1.0;
        var rel = e.GetPosition(this);
        double curScreenX = Position.X + rel.X * sc;
        double curScreenY = Position.Y + rel.Y * sc;

        int dx = (int)Math.Round(curScreenX - _pressScreenX);
        int dy = (int)Math.Round(curScreenY - _pressScreenY);

        if (!_dragged)
        {
            if (Math.Abs(dx) / sc < DragThreshold && Math.Abs(dy) / sc < DragThreshold)
                return;
            _dragged = true;
        }

        Position = new PixelPoint(_pressWindowPos.X + dx, _pressWindowPos.Y + dy);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (!_pressed) return;
        _pressed = false;

        if (_dragged)
        {
            // 刻意不把窗口钳制回屏幕内：宠物可以被拖到屏幕外（半个身子或整个）。
            // 找回来的方式是右键菜单「重置位置」，不需要去删配置文件。
            // 吸附是可选项、默认关闭；即便打开也只是贴边，不会把窗口推回来。
            if (_config.SnapToEdge) SnapToEdge();
        }
        else if (_config.Clickable)
        {
            // 没拖动 → 视为单击，触发动作
            PlayRandomAction();
            if (_config.VoiceOnClick)
            {
                _voice.PlayRandom(VoiceKind.Daily);
                ResetVoiceClock();
            }
        }

        _dragged = false;
    }

    private void SavePosition()
    {
        _config.WindowX = Position.X;
        _config.WindowY = Position.Y;
    }

    protected override void OnClosed(EventArgs e)
    {
        _autoTimer.Stop();
        _autoTimer.Tick -= OnAutoPlayTick;
        _sizeTimer.Stop();
        _sizeTimer.Tick -= OnSizeTick;
        _voiceTimer.Stop();
        _voiceTimer.Tick -= OnVoiceTick;
        _voice.Speaking -= OnVoiceSpeaking;
        _voice.Dispose();
        _bubble.HideNow();
        SavePosition();
        ConfigStore.Save(_config);
        _pet.Dispose();
        _model.Dispose();
        base.OnClosed(e);
    }
}
