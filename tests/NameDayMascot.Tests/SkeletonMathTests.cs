using NameDayMascot.Rendering;
using Xunit;

namespace NameDayMascot.Tests;

public class SkeletonMathTests
{
    [Fact]
    public void QuantileBox_IgnoresExtremeFrames()
    {
        var frames = new List<(float X0, float Y0, float X1, float Y1)>();

        // 100 个正常帧：0..99
        for (int i = 0; i < 100; i++)
            frames.Add((i, i, i + 10, i + 10));

        // 两个把绝对包围盒撑到 ±10000 的异常帧
        frames.Add((-10000, -10000, -9990, -9990));
        frames.Add((10000, 10000, 10010, 10010));

        var q = SkeletonModel.QuantileBox(frames);

        // 10% / 90% 分位应落在正常帧范围内，而不是被异常帧拖走
        Assert.InRange(q.X0, 5, 15);
        Assert.InRange(q.X1, 95, 105);
        Assert.InRange(q.Y0, 5, 15);
        Assert.InRange(q.Y1, 95, 105);
    }

    [Fact]
    public void QuantileBox_EmptyList_ReturnsZero()
    {
        var q = SkeletonModel.QuantileBox(new List<(float, float, float, float)>());

        Assert.Equal(0f, q.X0);
        Assert.Equal(0f, q.X1);
    }
}
