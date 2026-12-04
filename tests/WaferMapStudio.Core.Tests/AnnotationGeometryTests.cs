using WaferMapStudio.Core.Visuals;
using Xunit;

namespace WaferMapStudio.Core.Tests;

/// <summary>
/// 标注几何：命中（主体/手柄/未命中）、缩放补偿、手柄缩放、边界钳制。
/// 对齐参考项目 XGraphicsCanvas 的命中语义（-1 未命中、0 主体、&gt;0 手柄），
/// 这些规则靠界面手点难覆盖，故算法层单独测。
/// </summary>
public sealed class AnnotationGeometryTests
{
    private const double CanvasW = 400;
    private const double CanvasH = 300;

    private static MapAnnotation Rect(double x = 100, double y = 80, double size = 100) =>
        new(1, AnnotationShapeKind.Rectangle, x, y, size);

    private static MapAnnotation Ellipse(double x = 100, double y = 80, double size = 100) =>
        new(2, AnnotationShapeKind.Ellipse, x, y, size);

    // ========== 线宽换算 ==========

    [Fact]
    public void ToWorldLength_DividesByScale()
    {
        Assert.Equal(10.0, AnnotationGeometry.ToWorldLength(20, 2.0), 9);
    }

    [Fact]
    public void ToWorldLength_GuardsAgainstZeroScale()
    {
        var result = AnnotationGeometry.ToWorldLength(7, 0);
        Assert.True(double.IsFinite(result));
        Assert.True(result > 0);
    }

    // ========== 手柄中心 ==========

    [Theory]
    [InlineData(1, 100, 80)]
    [InlineData(2, 200, 80)]
    [InlineData(3, 200, 180)]
    [InlineData(4, 100, 180)]
    public void HandleCenter_ReturnsFourCorners(int handle, double x, double y)
    {
        var center = AnnotationGeometry.HandleCenter(Rect(), handle);
        Assert.Equal(x, center.X);
        Assert.Equal(y, center.Y);
    }

    [Fact]
    public void HandleCenter_InvalidHandle_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnotationGeometry.HandleCenter(Rect(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnotationGeometry.HandleCenter(Rect(), 5));
    }

    // ========== 命中判定 ==========

    [Fact]
    public void HitTest_PointInsideRectangle_BodyHandle()
    {
        var hit = AnnotationGeometry.HitTest(Rect(), new AnnotationPoint(150, 130), worldHandleSize: 7, worldTolerance: 6);
        Assert.Equal(AnnotationGeometry.BodyHandle, hit);
    }

    [Fact]
    public void HitTest_PointOutside_ReturnsNoHandle()
    {
        var hit = AnnotationGeometry.HitTest(Rect(), new AnnotationPoint(10, 10), worldHandleSize: 7, worldTolerance: 6);
        Assert.Equal(AnnotationGeometry.NoHandle, hit);
    }

    [Fact]
    public void HitTest_NearCorner_ReturnsHandleBeforeBody()
    {
        // 角落既在矩形范围内又是手柄，应优先手柄
        var hit = AnnotationGeometry.HitTest(Rect(), new AnnotationPoint(100, 80), worldHandleSize: 7, worldTolerance: 6);
        Assert.Equal(1, hit);
    }

    [Fact]
    public void HitTest_EllipseCorner_IsOutsideBody()
    {
        // 椭圆外接矩形的角不属于椭圆主体
        Assert.False(AnnotationGeometry.ContainsBody(Ellipse(), new AnnotationPoint(100, 80), tolerance: 0));
    }

    [Fact]
    public void HitTest_EllipseCenter_IsInsideBody()
    {
        Assert.True(AnnotationGeometry.ContainsBody(Ellipse(), new AnnotationPoint(150, 130), tolerance: 0));
    }

    // ========== 手柄缩放 ==========

    [Fact]
    public void Resize_BottomRightHandle_GrowsSize()
    {
        var a = Rect(100, 80, 100);
        var (x, y, size) = AnnotationGeometry.Resize(
            a, handle: 3, from: new AnnotationPoint(200, 180), to: new AnnotationPoint(240, 220),
            CanvasW, CanvasH);

        Assert.Equal(100, x); // 固定角（左上）不动
        Assert.Equal(80, y);
        Assert.Equal(140, size);
    }

    [Fact]
    public void Resize_TopLeftHandle_MovesOriginAndGrows()
    {
        var a = Rect(100, 80, 100);
        // 固定角右下 (200,180)，拖左上到 (60,40) → 边长 140，x=60,y=40
        var (x, y, size) = AnnotationGeometry.Resize(
            a, handle: 1, from: new AnnotationPoint(100, 80), to: new AnnotationPoint(60, 40),
            CanvasW, CanvasH);

        Assert.Equal(60, x);
        Assert.Equal(40, y);
        Assert.Equal(140, size);
    }

    [Fact]
    public void Resize_ClampsToCanvasBounds()
    {
        var a = Rect(100, 80, 100);
        // 右下手柄拖到远超画布，边长受画布右/下边界钳制
        var (x, y, size) = AnnotationGeometry.Resize(
            a, handle: 3, from: new AnnotationPoint(200, 180), to: new AnnotationPoint(1000, 1000),
            CanvasW, CanvasH);

        Assert.True(x + size <= CanvasW + 1e-9);
        Assert.True(y + size <= CanvasH + 1e-9);
    }

    [Fact]
    public void Resize_NeverBelowMinSize()
    {
        var a = Rect(100, 80, 100);
        var (_, _, size) = AnnotationGeometry.Resize(
            a, handle: 3, from: new AnnotationPoint(200, 180), to: new AnnotationPoint(100, 80),
            CanvasW, CanvasH);

        Assert.Equal(AnnotationGeometry.MinSize, size);
    }

    // ========== 移动钳制 ==========

    [Fact]
    public void MoveBy_AppliesDelta()
    {
        var a = Rect(100, 80, 100);
        var (x, y) = AnnotationGeometry.MoveBy(
            a, from: new AnnotationPoint(150, 130), to: new AnnotationPoint(170, 110),
            CanvasW, CanvasH);

        Assert.Equal(120, x);
        Assert.Equal(60, y);
    }

    [Fact]
    public void MoveBy_ClampsToCanvas()
    {
        var a = Rect(100, 80, 100);
        var (x, y) = AnnotationGeometry.MoveBy(
            a, from: new AnnotationPoint(0, 0), to: new AnnotationPoint(-1000, -1000),
            CanvasW, CanvasH);

        Assert.Equal(0, x);
        Assert.Equal(0, y);
    }

    [Fact]
    public void ClampRect_KeepsInsideCanvas()
    {
        var (x, y, size) = AnnotationGeometry.ClampRect(-10, 250, 100, CanvasW, CanvasH);
        Assert.Equal(0, x);
        Assert.Equal(200, y); // 300 - 100
        Assert.Equal(100, size);
    }
}
