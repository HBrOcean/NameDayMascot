using System;
using System.Collections.Generic;
using SkiaSharp;
using Spine;

namespace NameDayMascot.Rendering;

/// <summary>
/// 把 Spine 骨架绘制到一张普通 SkiaSharp 画布（缩略图、--dump 等离屏场景）。
///
/// 实时桌宠不再走这里，而是用 SpineDrawOperation 直接画到 Avalonia 的渲染画布；
/// 两者共用 SpineDrawListBuilder，几何算法只有一份。
/// </summary>
public sealed class SpineCanvasRenderer : IDisposable
{
    private readonly SpineDrawListBuilder _builder = new();

    // 每张贴图一个 shader，避免同一帧内反复创建
    private readonly Dictionary<SKImage, SKShader> _shaders = new();

    private readonly SKPaint _paint = new()
    {
        IsAntialias = true,
        FilterQuality = SKFilterQuality.High,
    };

    public void Draw(SKCanvas canvas, Skeleton skeleton, SkeletonModel model)
    {
        var commands = _builder.Build(skeleton, model);
        try
        {
            foreach (var cmd in commands)
            {
                _paint.Shader = GetShader(cmd.Image);
                _paint.Color = SKColors.White;
                _paint.BlendMode = cmd.BlendMode;

                // DrawVertices 的 blendMode 参数是「顶点色 × 纹理采样」的混合方式，
                // 必须是 Modulate（相乘）；图层合成模式已经设在 paint.BlendMode 上。
                canvas.DrawVertices(cmd.Vertices, SKBlendMode.Modulate, _paint);
            }
        }
        finally
        {
            foreach (var cmd in commands) cmd.Dispose();
        }
    }

    private SKShader GetShader(SKImage image)
    {
        if (_shaders.TryGetValue(image, out var s)) return s;
        s = SKShader.CreateImage(image, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        _shaders[image] = s;
        return s;
    }

    public void Dispose()
    {
        foreach (var kv in _shaders) kv.Value?.Dispose();
        _shaders.Clear();
        _paint.Dispose();
    }
}
