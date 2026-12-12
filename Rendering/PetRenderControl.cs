using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Spine;

namespace NameDayMascot.Rendering;

/// <summary>
/// 桌宠渲染控件：每帧把 Spine 姿态翻译成不可变绘制指令，交给
/// SpineDrawOperation 直接在 Avalonia 的 Skia 画布上画。
///
/// 旧实现是「CPU SKSurface 光栅 → 拷进 WriteableBitmap」，每帧要做一次
/// 整屏像素拷贝；现在这条链路完全去掉了，透明窗口也能保持高 DPI 清晰。
/// 30fps 更新，复用几何缓冲，避免每帧分配大数组。
/// </summary>
public sealed class PetRenderControl : Control, IDisposable
{
    private readonly SkeletonModel _model;
    private readonly SpineDrawListBuilder _builder = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private List<SpineDrawCommand>? _pendingCommands;
    private bool _disposed;

    // 视框：以「静态包围盒中心」为中心的半宽/半高，可随动作幅度扩张。
    //
    // 为什么只存半宽半高、中心固定：
    //   若存 minX/minY/maxX/maxY 四边，四边各自独立插值，
    //   视框中心就会漂移，绘制时角色跟着左右上下跑。
    //   锁定中心后，视框永远对称扩张，角色始终在窗口正中间。
    private float _halfW, _halfH;

    /// <summary>上一次视框扩张的时刻。收缩前要等一小会儿，避免连续动作之间窗口来回缩涨。</summary>
    private float _lastGrowTime;

    // 算当前帧包围盒用的临时缓冲（够长就不重新分配）
    private float[] _boundsBuf = new float[256];

    // 安全边距：绘制框相对「静态包围盒」的放大比例，四周各留这么多。
    // 横向给得多一些 —— 技能动画大多是左右挥动，纵向主要是轻微起伏。
    public const double PadX = 0.25;
    public const double PadY = 0.12;

    /// <summary>
    /// 角色「脚底线」到窗口下沿的固定距离（DIP）。
    /// 必须是常数：窗口随动作长高时，用比例会让脚跟着下滑。
    /// </summary>
    public const double GroundInset = 12;

    /// <summary>桌宠缩放（DIP）。</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>是否允许渲染循环运行（窗口隐藏时应置 false，避免空跑）。</summary>
    public bool Running { get; set; } = true;

    /// <summary>上下浮动（轻微正弦漂浮，像在呼吸）。</summary>
    public bool Bobbing { get; set; }

    /// <summary>水平翻转（左右镜像）。</summary>
    public bool Flip { get; set; }

    /// <summary>视框是否跟随动作幅度扩张。关掉则永远用静态包围盒。</summary>
    public bool DynamicView { get; set; } = true;

    public SkeletonModel Model => _model;

    public PetRenderControl(SkeletonModel model)
    {
        _model = model;
        ResetView();

        // 30fps：桌面挂件足够顺，且比 60fps 省一半 CPU
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, OnFrame);
        _timer.Start();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!Running || _disposed) return;

        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _lastSeconds, 0.0, 0.1);
        _lastSeconds = now;

        _model.Update(dt);
        UpdateView();

        // 上一帧还没被 Render 取走（窗口刚隐藏/布局还没完成）→ 直接释放，避免堆积
        _pendingCommands?.ForEach(c => c.Dispose());
        _pendingCommands = _builder.Build(_model.Skeleton, _model);

        InvalidateVisual();
    }

    private double _lastSeconds;

    /// <summary>
    /// 控件期望的 DIP 尺寸 = 视框 × 缩放 × (1 + 边距)。
    /// 这里的边距和绘制时的边距用的是同一组常量，两边必须同步。
    /// </summary>
    public Size DesiredPetSize
    {
        get
        {
            double w = _halfW * 2.0 * Scale;
            double h = _halfH * 2.0 * Scale;

            // 高度额外加上脚底的 GroundInset：角色从底边往上长，
            // 那段留给「脚底离窗口下沿」的空白必须在窗口里，否则头顶会被裁。
            return new Size(Math.Max(1, w * (1 + PadX)),
                            Math.Max(1, h * (1 + PadY) + GroundInset));
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_disposed) return;

        var commands = _pendingCommands;
        if (commands != null)
        {
            _pendingCommands = null;   // 所有权交给 draw operation，由它在 Dispose 里释放
        }
        else
        {
            // 没有新帧（比如窗口 resize 触发的重绘）→ 用当前姿态补一份快照
            commands = _builder.Build(_model.Skeleton, _model);
        }

        if (commands.Count == 0) return;

        float bobPx = Bobbing
            ? (float)Math.Sin(_clock.Elapsed.TotalSeconds * 1.8) * 5f
            : 0f;

        context.Custom(new SpineDrawOperation(
            new Rect(Bounds.Size),
            commands,
            Bounds.Width,
            Bounds.Height,
            Scale,
            Flip,
            _model.AnchorX,
            _model.AnchorY,
            GroundInset,
            bobPx));
    }

    /// <summary>
    /// 更新视框：只算半宽/半高，中心固定为静态包围盒中心。
    ///
    /// 只用「模型顶点」计算，绝不参考窗口尺寸 —— 否则会形成
    /// 「窗口变大 → 比例变大 → 视框变大 → 窗口更大」的反馈环。
    ///
    /// 扩张立即生效、收缩才平滑：动作起手那几帧必须马上让开。
    /// </summary>
    private void UpdateView()
    {
        var sb = _model.Bounds;
        float ax = _model.AnchorX;
        float ay = _model.AnchorY;

        float statHalfW = Math.Max(1e-3f, Math.Max(ax - sb.MinX, sb.MaxX - ax));
        float statHalfH = Math.Max(1e-3f, Math.Max(ay - sb.MinY, sb.MaxY - ay));

        float targetW = statHalfW;
        float targetH = statHalfH;

        if (DynamicView && TryGetFrameBounds(out var fb))
        {
            float needW = Math.Max(ax - fb.MinX, fb.MaxX - ax);
            float needH = Math.Max(ay - fb.MinY, fb.MaxY - ay);

            if (needW > targetW) targetW = needW;
            if (needH > targetH) targetH = needH;

            // 限制最大扩张倍率：个别动画会让骨架整体位移到很远，
            // 不设上限的话窗口会瞬间撑到半个屏幕
            const float MaxExpand = 1.5f;
            targetW = Math.Min(targetW, statHalfW * MaxExpand);
            targetH = Math.Min(targetH, statHalfH * MaxExpand);
        }

        if (targetW < statHalfW) targetW = statHalfW;
        if (targetH < statHalfH) targetH = statHalfH;

        // 扩张立即生效；收缩前留 1 秒宽限
        float now = (float)_clock.Elapsed.TotalSeconds;
        const float ShrinkDelay = 1.0f;
        const float ShrinkK = 0.12f;

        if (targetW > _halfW) { _halfW = targetW; _lastGrowTime = now; }
        else if (now - _lastGrowTime > ShrinkDelay) _halfW += (targetW - _halfW) * ShrinkK;

        if (targetH > _halfH) { _halfH = targetH; _lastGrowTime = now; }
        else if (now - _lastGrowTime > ShrinkDelay) _halfH += (targetH - _halfH) * ShrinkK;
    }

    /// <summary>把视框立刻复位到静态包围盒（关闭动态尺寸时用）。</summary>
    public void ResetView()
    {
        var b = _model.Bounds;
        _halfW = Math.Max(1e-3f, Math.Max(_model.AnchorX - b.MinX, b.MaxX - _model.AnchorX));
        _halfH = Math.Max(1e-3f, Math.Max(_model.AnchorY - b.MinY, b.MaxY - _model.AnchorY));
    }

    /// <summary>取当前帧实际顶点包围盒（Spine 本地坐标）。</summary>
    private bool TryGetFrameBounds(out (float MinX, float MinY, float MaxX, float MaxY) bounds)
    {
        bounds = default;
        if (_disposed) return false;

        float x0 = float.MaxValue, y0 = float.MaxValue;
        float x1 = float.MinValue, y1 = float.MinValue;

        foreach (var slot in _model.Skeleton.DrawOrder)
        {
            if (slot.Attachment is not VertexAttachment va || va.WorldVerticesLength < 2) continue;

            int need = va.WorldVerticesLength;
            if (_boundsBuf.Length < need) _boundsBuf = new float[need];

            va.ComputeWorldVertices(slot, _boundsBuf);
            for (int i = 0; i + 1 < need; i += 2)
            {
                if (_boundsBuf[i] < x0) x0 = _boundsBuf[i];
                if (_boundsBuf[i] > x1) x1 = _boundsBuf[i];
                if (_boundsBuf[i + 1] < y0) y0 = _boundsBuf[i + 1];
                if (_boundsBuf[i + 1] > y1) y1 = _boundsBuf[i + 1];
            }
        }

        if (x0 > x1 || y0 > y1) return false;

        bounds = (x0, y0, x1, y1);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Stop();
        _pendingCommands?.ForEach(c => c.Dispose());
        _pendingCommands = null;
    }
}
