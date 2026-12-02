namespace WaferMap.MapTransform;

/// <summary>
/// 图谱镜像/旋转类型。语义与 <c>InteVega.CBB.AOI.Wafer.MapFunction.MapRotateFlipType</c> 对齐，
/// 描述的是"相对原始图谱"的几何变换。
/// </summary>
public enum MapFlipType
{
    /// <summary>不翻转（原样返回）。</summary>
    Normal = 0,

    /// <summary>顺时针旋转 90°（网格行列互换，并做一次垂直翻转）。</summary>
    Degrees90 = 1,

    /// <summary>顺时针旋转 180°（等价于水平 + 垂直两次翻转）。</summary>
    Degrees180 = 2,

    /// <summary>顺时针旋转 270°（网格行列互换，并做一次水平翻转）。</summary>
    Degrees270 = 3,

    /// <summary>垂直翻转（沿水平轴镜像，行号上下颠倒）。</summary>
    FlipVertical = 4,

    /// <summary>水平翻转（沿垂直轴镜像，列号左右颠倒）。</summary>
    FlipHorizontal = 5,
}
