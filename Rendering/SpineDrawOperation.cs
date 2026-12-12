using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace NameDayMascot.Rendering;

/// <summary>
/// 直接画到 Avalonia 渲染线程的 Skia 画布上。
///
/// 相比旧实现（CPU SKSurface 光栅 → 逐行拷进 WriteableBitmap），这里：
///   * 不分配整帧位图，也不做 700×900×4 的像素拷贝；
///   * 由 Avalonia 的 Skia 后端决定 CPU/GPU 目标，窗口缩放时天然清晰；
///   * 绘制指令是不可变快照，UI 线程推进动画、渲染线程消费，不用加锁。
/// </summary>
public sealed class SpineDrawOperation : ICustomDrawOperation
{
    private readonly IReadOnlyList<SpineDrawCommand> _commands;
    private readonly double _surfaceWidth;
    private readonly double _surfaceHeight;
    private readonly double _scale;
    private readonly bool _flip;
    private readonly float _anchorX;
    private readonly float _anchorY;
    private readonly double _groundInset;
    private readonly float _bobPx;

    public Rect Bounds { get; }

    public SpineDrawOperation(
        Rect bounds,
        IReadOnlyList<SpineDrawCommand> commands,
        double surfaceWidth,
        double surfaceHeight,
        double scale,
        bool flip,
        float anchorX,
        float anchorY,
        double groundInset,
        float bobPx)
    {
        Bounds = bounds;
        _commands = commands;
        _surfaceWidth = surfaceWidth;
        _surfaceHeight = surfaceHeight;
        _scale = scale;
        _flip = flip;
        _anchorX = anchorX;
        _anchorY = anchorY;
        _groundInset = groundInset;
        _bobPx = bobPx;
    }

    /// <summary>命中测试交给上层控件处理；这里不额外吞事件。</summary>
    public bool HitTest(Point p) => false;

    public bool Equals(ICustomDrawOperation? other) => false;

    public void Render(ImmediateDrawingContext context)
    {
        var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (feature is null) return;

        using var lease = feature.Lease();
        var canvas = lease.SkCanvas;

        canvas.Save();
        try
        {
            // 脚底线钉在窗口下沿上方固定距离；水平钉在窗口正中。
            float ground = (float)(_surfaceHeight - _groundInset) + _bobPx;
            canvas.Translate((float)(_surfaceWidth * 0.5), ground);

            // Spine 的 Y 轴向上，Skia 的 Y 轴向下，所以纵向取负。
            float s = (float)_scale;
            canvas.Scale(_flip ? -s : s, -s);
            canvas.Translate(-_anchorX, -_anchorY);

            using var paint = new SKPaint
            {
                IsAntialias = true,
                FilterQuality = SKFilterQuality.Medium,
            };

            Dictionary<SKImage, SKShader>? shaders = null;
            try
            {
                foreach (var cmd in _commands)
                {
                    shaders ??= new Dictionary<SKImage, SKShader>();
                    if (!shaders.TryGetValue(cmd.Image, out var shader))
                    {
                        shader = SKShader.CreateImage(
                            cmd.Image, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
                        shaders[cmd.Image] = shader;
                    }

                    paint.Shader = shader;
                    paint.Color = SKColors.White;
                    paint.BlendMode = cmd.BlendMode;
                    canvas.DrawVertices(cmd.Vertices, SKBlendMode.Modulate, paint);
                }
            }
            finally
            {
                if (shaders != null)
                    foreach (var kv in shaders) kv.Value.Dispose();
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    public void Dispose()
    {
        foreach (var cmd in _commands) cmd.Dispose();
    }
}
