namespace WaferMapStudio.Core.Visuals;

/// <summary>
/// 标注图形的纯几何：命中判定、手柄换算、尺寸/位置换算、缩放补偿、边界钳制。
///
/// 对齐参考项目 XGraphicsCanvas / GraphicsItemViewModelBase 的设计：
/// <list type="bullet">
/// <item>命中返回值语义一致：-1 未命中、0 命中主体、&gt;0 命中手柄编号。</item>
/// <item>手柄屏幕尺寸与命中容差通过 <c>Length(devicePixels)</c> 换算成世界长度，
/// 保证放大后手柄/线宽在屏幕上大小恒定（本类只接收换算后的世界值，不依赖缩放类）。</item>
/// <item>拖动按「起点→终点」增量推进，逐帧由调用方保证。</item>
/// </list>
/// 无 WPF 依赖，便于单测覆盖边界。
/// </summary>
public static class AnnotationGeometry
{
    /// <summary>未命中。</summary>
    public const int NoHandle = -1;

    /// <summary>命中主体。</summary>
    public const int BodyHandle = 0;

    /// <summary>四角手柄编号：1=左上、2=右上、3=右下、4=左下。</summary>
    public const int HandleCount = 4;

    /// <summary>选中手柄的屏幕尺寸（像素）。</summary>
    public const double HandleScreenSize = 7.0;

    /// <summary>命中判定的额外容差（像素），便于点中小手柄。</summary>
    public const double HitTolerancePixels = 6.0;

    /// <summary>标注最小边长（世界单位），再小手柄会重叠、也无法点中。</summary>
    public const double MinSize = 8.0;

    /// <summary>把屏幕像素长度换算为世界长度（缩放补偿）。</summary>
    public static double ToWorldLength(double devicePixels, double scale)
    {
        var safe = scale > 0.000001 ? scale : 0.000001;
        return devicePixels / safe;
    }

    /// <summary>指定手柄的世界坐标中心。handle 取值 1..4，其余抛出。</summary>
    public static AnnotationPoint HandleCenter(MapAnnotation a, int handle)
    {
        var right = a.X + a.Size;
        var bottom = a.Y + a.Size;
        return handle switch
        {
            1 => new AnnotationPoint(a.X, a.Y),
            2 => new AnnotationPoint(right, a.Y),
            3 => new AnnotationPoint(right, bottom),
            4 => new AnnotationPoint(a.X, bottom),
            _ => throw new ArgumentOutOfRangeException(nameof(handle), handle, "手柄编号必须为 1..4。"),
        };
    }

    /// <summary>
    /// 命中测试：优先四角手柄（返回 1..4），其次主体（返回 <see cref="BodyHandle"/>），否则
    /// <see cref="NoHandle"/>。命中容差与手柄尺寸均为世界长度（由调用方按缩放换算）。
    /// </summary>
    public static int HitTest(MapAnnotation a, AnnotationPoint world,
        double worldHandleSize, double worldTolerance)
    {
        var half = (worldHandleSize + worldTolerance) / 2;
        for (var handle = 1; handle <= HandleCount; handle++)
        {
            var center = HandleCenter(a, handle);
            if (Math.Abs(world.X - center.X) <= half && Math.Abs(world.Y - center.Y) <= half)
            {
                return handle;
            }
        }

        return ContainsBody(a, world, worldTolerance) ? BodyHandle : NoHandle;
    }

    /// <summary>主体命中：矩形用范围判定（含容差），椭圆用归一化距离判定。</summary>
    public static bool ContainsBody(MapAnnotation a, AnnotationPoint world, double tolerance)
    {
        if (a.ShapeKind == AnnotationShapeKind.Rectangle)
        {
            return world.X >= a.X - tolerance && world.X <= a.X + a.Size + tolerance
                   && world.Y >= a.Y - tolerance && world.Y <= a.Y + a.Size + tolerance;
        }

        var radius = a.Size / 2;
        if (radius <= 0)
        {
            return false;
        }

        var cx = a.X + radius;
        var cy = a.Y + radius;
        var nx = (world.X - cx) / (radius + tolerance);
        var ny = (world.Y - cy) / (radius + tolerance);
        return nx * nx + ny * ny <= 1.0;
    }

    /// <summary>
    /// 手柄缩放：拖某角、对角固定，保持正方形；返回钳制后的 (X, Y, Size)。
    /// 尺寸上限受「固定角到画布对边」的距离约束，保证缩放后整图仍在画布内。
    /// </summary>
    public static (double X, double Y, double Size) Resize(
        MapAnnotation a, int handle, AnnotationPoint from, AnnotationPoint to,
        double canvasWidth, double canvasHeight)
    {
        var right = a.X + a.Size;
        var bottom = a.Y + a.Size;

        // 固定角（对角）与可用最大边长
        var fixedX = handle switch { 1 or 4 => right, _ => a.X };
        var fixedY = handle switch { 1 or 2 => bottom, _ => a.Y };
        var maxSize = handle switch
        {
            1 => Math.Min(fixedX, fixedY),
            2 => Math.Min(Math.Max(0, canvasWidth - fixedX), fixedY),
            3 => Math.Min(Math.Max(0, canvasWidth - fixedX), Math.Max(0, canvasHeight - fixedY)),
            4 => Math.Min(fixedX, Math.Max(0, canvasHeight - fixedY)),
            _ => throw new ArgumentOutOfRangeException(nameof(handle), handle, "手柄编号必须为 1..4。"),
        };
        maxSize = Math.Max(MinSize, maxSize);

        var desired = Math.Max(Math.Abs(to.X - fixedX), Math.Abs(to.Y - fixedY));
        var size = Math.Clamp(desired, MinSize, maxSize);

        var x = handle is 1 or 4 ? fixedX - size : fixedX;
        var y = handle is 1 or 2 ? fixedY - size : fixedY;

        return ClampRect(x, y, size, canvasWidth, canvasHeight);
    }

    /// <summary>整体移动：按增量平移后钳制在画布内，保持尺寸不变。</summary>
    public static (double X, double Y) MoveBy(
        MapAnnotation a, AnnotationPoint from, AnnotationPoint to,
        double canvasWidth, double canvasHeight)
    {
        var x = a.X + (to.X - from.X);
        var y = a.Y + (to.Y - from.Y);
        var clamped = ClampRect(x, y, a.Size, canvasWidth, canvasHeight);
        return (clamped.X, clamped.Y);
    }

    /// <summary>把矩形钳制在 [0, canvasW]×[0, canvasH] 内；尺寸超限时以画布短边为上限。</summary>
    public static (double X, double Y, double Size) ClampRect(
        double x, double y, double size, double canvasWidth, double canvasHeight)
    {
        var safeW = Math.Max(0, canvasWidth);
        var safeH = Math.Max(0, canvasHeight);
        var bounded = Math.Min(Math.Max(size, MinSize), Math.Max(MinSize, Math.Min(safeW, safeH)));
        var maxX = Math.Max(0, safeW - bounded);
        var maxY = Math.Max(0, safeH - bounded);
        return (Math.Clamp(x, 0, maxX), Math.Clamp(y, 0, maxY), bounded);
    }
}
