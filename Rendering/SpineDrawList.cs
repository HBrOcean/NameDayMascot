using System;
using System.Collections.Generic;
using SkiaSharp;
using Spine;

namespace NameDayMascot.Rendering;

/// <summary>
/// 一帧的 Spine 绘制指令：顶点已经在构建时算好并复制进 SKVertices，
/// 渲染线程只能读、不能改，因此可以安全地跨线程交给 Skia 画布。
/// </summary>
public sealed class SpineDrawCommand : IDisposable
{
    public SKImage Image { get; }
    public SKVertices Vertices { get; }
    public SKBlendMode BlendMode { get; }

    private bool _disposed;

    public SpineDrawCommand(SKImage image, SKVertices vertices, SKBlendMode blendMode)
    {
        Image = image;
        Vertices = vertices;
        BlendMode = blendMode;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Vertices.Dispose();
    }
}

/// <summary>
/// 把当前骨架姿态翻译成不可变的绘制指令列表。
///
/// 与旧的 SpineCanvasRenderer 相比，这里只负责「算几何」，
/// 不碰窗口、不碰位图，也不持有 SKShader；因此：
///   * 可以在 UI 线程构建，渲染线程消费，天然没有竞态；
///   * 同一套几何逻辑同时服务桌宠实时渲染、缩略图和 --dump。
/// </summary>
public sealed class SpineDrawListBuilder
{
    private readonly SkeletonClipping _clipper = new();
    private float[] _verts = new float[1024];

    private readonly Dictionary<int, SKPoint[]> _posPool = new();
    private readonly Dictionary<int, SKPoint[]> _texPool = new();
    private readonly Dictionary<int, SKColor[]> _colPool = new();
    private readonly Dictionary<int, ushort[]> _idxPool = new();

    private static readonly ushort[] QuadIndices = { 0, 1, 2, 2, 3, 0 };

    public List<SpineDrawCommand> Build(Skeleton skeleton, SkeletonModel model)
    {
        // 上一帧如果有未闭合的裁剪区，先收尾，避免把这一帧的内容也裁掉
        if (_clipper.IsClipping) _clipper.ClipEnd();

        var commands = new List<SpineDrawCommand>(32);

        foreach (var slot in skeleton.DrawOrder)
        {
            var attachment = slot.Attachment;
            if (attachment == null) continue;

            if (attachment is ClippingAttachment clip)
            {
                _clipper.ClipStart(slot, clip);
                continue;
            }

            if (attachment is RegionAttachment region)
                AddRegion(commands, slot, region, model);
            else if (attachment is MeshAttachment mesh)
                AddMesh(commands, slot, mesh, model);

            if (_clipper.IsClipping) _clipper.ClipEnd(slot);
        }

        return commands;
    }

    private void AddRegion(List<SpineDrawCommand> commands, Slot slot, RegionAttachment region,
        SkeletonModel model)
    {
        EnsureVerts(8);
        region.ComputeWorldVertices(slot, _verts, 0, 2);

        var image = model.GetImage(region.Region);
        if (image == null) return;

        float pw = model.PageWidth(region.Region);
        float ph = model.PageHeight(region.Region);

        var pos = Rent(_posPool, 4);
        var tex = Rent(_texPool, 4);
        for (int i = 0; i < 4; i++)
        {
            pos[i] = new SKPoint(_verts[i * 2], _verts[i * 2 + 1]);
            tex[i] = new SKPoint(region.UVs[i * 2] * pw, region.UVs[i * 2 + 1] * ph);
        }

        var color = Tint(slot, region.R, region.G, region.B, region.A);
        AddCommand(commands, image, pos, tex, QuadIndices, color, slot.Data.BlendMode);
    }

    private void AddMesh(List<SpineDrawCommand> commands, Slot slot, MeshAttachment mesh,
        SkeletonModel model)
    {
        int count = mesh.WorldVerticesLength;
        if (count < 6) return;

        EnsureVerts(count);
        mesh.ComputeWorldVertices(slot, 0, count, _verts, 0, 2);

        var image = model.GetImage(mesh.Region);
        if (image == null) return;

        float pw = model.PageWidth(mesh.Region);
        float ph = model.PageHeight(mesh.Region);
        var uvs = mesh.UVs;
        var color = Tint(slot, mesh.R, mesh.G, mesh.B, mesh.A);

        if (_clipper.IsClipping)
        {
            _clipper.ClipTriangles(_verts, mesh.Triangles, mesh.Triangles.Length, uvs);
            var cv = _clipper.ClippedVertices;
            var ct = _clipper.ClippedTriangles;
            int vcount = cv.Count / 4;
            if (vcount < 3 || ct.Count < 3) return;

            var pos = Rent(_posPool, vcount);
            var tex = Rent(_texPool, vcount);
            var cArr = cv.Items;
            for (int i = 0; i < vcount; i++)
            {
                pos[i] = new SKPoint(cArr[i * 4], cArr[i * 4 + 1]);
                tex[i] = new SKPoint(cArr[i * 4 + 2] * pw, cArr[i * 4 + 3] * ph);
            }

            var idx = Rent(_idxPool, ct.Count);
            var tArr = ct.Items;
            for (int i = 0; i < ct.Count; i++) idx[i] = (ushort)tArr[i];

            AddCommand(commands, image, pos, tex, idx, color, slot.Data.BlendMode);
            return;
        }

        int meshVerts = count / 2;
        var pos2 = Rent(_posPool, meshVerts);
        var tex2 = Rent(_texPool, meshVerts);
        for (int i = 0; i < meshVerts; i++)
        {
            pos2[i] = new SKPoint(_verts[i * 2], _verts[i * 2 + 1]);
            tex2[i] = new SKPoint(uvs[i * 2] * pw, uvs[i * 2 + 1] * ph);
        }

        var tris = mesh.Triangles;
        var idx2 = Rent(_idxPool, tris.Length);
        for (int i = 0; i < tris.Length; i++) idx2[i] = (ushort)tris[i];

        AddCommand(commands, image, pos2, tex2, idx2, color, slot.Data.BlendMode);
    }

    private void AddCommand(List<SpineDrawCommand> commands, SKImage image,
        SKPoint[] pos, SKPoint[] tex, ushort[] idx, SKColor color, BlendMode blend)
    {
        var colors = Rent(_colPool, pos.Length);
        for (int i = 0; i < colors.Length; i++) colors[i] = color;

        // CreateCopy 会把顶点/UV/颜色/索引全部复制走，因此这里的池化数组
        // 可以在下一帧安全复用，不会和渲染线程读到一半的数据打架。
        var vertices = SKVertices.CreateCopy(
            SKVertexMode.Triangles,
            pos,
            tex,
            colors,
            idx);

        if (vertices == null) return;

        commands.Add(new SpineDrawCommand(image, vertices, ToSkia(blend)));
    }

    private static SKColor Tint(Slot slot, float r, float g, float b, float a)
    {
        // CPU 光栅 surface 的 DrawVertices 按非预乘（straight）处理顶点色，这里给直通色
        float aa = a * slot.A;
        return new SKColor(
            (byte)Math.Clamp((int)(r * slot.R * 255f), 0, 255),
            (byte)Math.Clamp((int)(g * slot.G * 255f), 0, 255),
            (byte)Math.Clamp((int)(b * slot.B * 255f), 0, 255),
            (byte)Math.Clamp((int)(aa * 255f), 0, 255));
    }

    private static SKBlendMode ToSkia(BlendMode mode) => mode switch
    {
        BlendMode.Additive => SKBlendMode.Plus,
        BlendMode.Multiply => SKBlendMode.Multiply,
        BlendMode.Screen => SKBlendMode.Screen,
        _ => SKBlendMode.SrcOver,
    };

    private void EnsureVerts(int n)
    {
        if (_verts.Length < n) _verts = new float[n];
    }

    private T[] Rent<T>(Dictionary<int, T[]> pool, int n)
    {
        if (!pool.TryGetValue(n, out var a))
        {
            a = new T[n];
            pool[n] = a;
        }
        return a;
    }
}
