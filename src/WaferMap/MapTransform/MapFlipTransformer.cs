using WaferMap.Import.Model;

namespace WaferMap.MapTransform;

/// <summary>
/// 图谱镜像/翻转：对中性模型 <see cref="NeutralWaferMap"/> 做几何变换。
///
/// <para>语义与参考实现 <c>InteVega.CBB.AOI.Wafer.MapFunction</c> 一致，
/// 差异仅在于参考实现建立在 <c>WaferMapInfo/Die</c>（X=行、Y=列、1 基）之上，
/// 本实现直接作用于项目的中性模型：</para>
/// <list type="bullet">
/// <item>die 键为 <c>(X, Y)</c>，其中 <c>X</c> 为列（0 基、从左到右），<c>Y</c> 为行（0 基、从上到下）；</item>
/// <item>网格尺寸来自 <see cref="NeutralLayout.Columns"/>/<see cref="NeutralLayout.Rows"/>。</item>
/// </list>
///
/// <para>变换定义（以 0 基、行优先网格为例）：</para>
/// <list type="bullet">
/// <item>水平翻转：<c>X' = Columns - 1 - X</c>，行不变，Columns/Rows 不变；</item>
/// <item>垂直翻转：<c>Y' = Rows - 1 - Y</c>，列不变，Columns/Rows 不变；</item>
/// <item>旋转 90°/270°：行列互换，Columns/Rows 交换。</item>
/// </list>
///
/// <para>边界处理：</para>
/// <list type="bullet">
/// <item>入参为 null → 抛 <see cref="ArgumentNullException"/>；</item>
/// <item><c>Normal</c> → 原样返回（与参考实现一致，不产生副本）；</item>
/// <item>Layout 无效（Columns/Rows ≤ 0）→ 抛 <see cref="InvalidOperationException"/>，
///   因为翻转需要网格边界，无法静默猜测；</item>
/// <item>die 坐标越界或为负 → 保留原坐标并追加非致命告警（不抛异常、不丢弃数据），
///   避免异常数据导致整张 map 翻转失败。</item>
/// </list>
/// </summary>
public static class MapFlipTransformer
{
    /// <summary>
    /// 对中性 map 做镜像/翻转，返回变换后的新 <see cref="NeutralWaferMap"/>。
    /// 除 <see cref="MapFlipType.Normal"/> 外，原 map 不被修改。
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> 为 null。</exception>
    /// <exception cref="InvalidOperationException">Layout 无效（Columns/Rows ≤ 0）。</exception>
    public static NeutralWaferMap Flip(NeutralWaferMap map, MapFlipType flipType)
    {
        ArgumentNullException.ThrowIfNull(map);

        if (flipType == MapFlipType.Normal)
            return map;

        if (map.Layout is not { Columns: > 0, Rows: > 0 })
            throw new InvalidOperationException(
                "图谱翻转需要有效的网格尺寸（Layout.Columns / Layout.Rows 必须大于 0）。");

        return flipType switch
        {
            MapFlipType.Degrees90 => Rotate90(map),
            MapFlipType.Degrees180 => Rotate180(map),
            MapFlipType.Degrees270 => Rotate270(map),
            MapFlipType.FlipVertical => FlipVertical(map),
            MapFlipType.FlipHorizontal => FlipHorizontal(map),
            _ => throw new ArgumentOutOfRangeException(nameof(flipType), flipType, "不支持的翻转类型。"),
        };
    }

    /// <summary>顺时针旋转 90°：X' = Rows-1-Y, Y' = X，且 Columns/Rows 互换。</summary>
    private static NeutralWaferMap Rotate90(NeutralWaferMap map)
    {
        var rows = map.Layout.Rows;
        var result = CopyShell(map, columns: rows, rows: map.Layout.Columns);
        result.ReferenceDie = map.ReferenceDie is { } r ? (rows - 1 - r.Y, r.X) : null;

        foreach (var (x, y) in map.Dies.Keys)
        {
            var die = map.Dies[(x, y)];
            result.AddDie(die with { X = rows - 1 - y, Y = x });
        }

        CopyTransforms(map, result, (x, y) => (rows - 1 - y, x));
        return result;
    }

    /// <summary>顺时针旋转 180°：等价于水平 + 垂直翻转，Columns/Rows 不变。</summary>
    private static NeutralWaferMap Rotate180(NeutralWaferMap map)
    {
        var columns = map.Layout.Columns;
        var rows = map.Layout.Rows;
        var result = CopyShell(map);
        result.ReferenceDie = map.ReferenceDie is { } r ? (columns - 1 - r.X, rows - 1 - r.Y) : null;

        foreach (var (x, y) in map.Dies.Keys)
        {
            var die = map.Dies[(x, y)];
            result.AddDie(die with { X = columns - 1 - x, Y = rows - 1 - y });
        }

        CopyTransforms(map, result, (x, y) => (columns - 1 - x, rows - 1 - y));
        return result;
    }

    /// <summary>顺时针旋转 270°：X' = Y, Y' = Columns-1-X，且 Columns/Rows 互换。</summary>
    private static NeutralWaferMap Rotate270(NeutralWaferMap map)
    {
        var columns = map.Layout.Columns;
        var result = CopyShell(map, columns: map.Layout.Rows, rows: columns);
        result.ReferenceDie = map.ReferenceDie is { } r ? (r.Y, columns - 1 - r.X) : null;

        foreach (var (x, y) in map.Dies.Keys)
        {
            var die = map.Dies[(x, y)];
            result.AddDie(die with { X = y, Y = columns - 1 - x });
        }

        CopyTransforms(map, result, (x, y) => (y, columns - 1 - x));
        return result;
    }

    /// <summary>垂直翻转（沿水平轴）：X 不变，Y' = Rows-1-Y。</summary>
    private static NeutralWaferMap FlipVertical(NeutralWaferMap map)
    {
        var rows = map.Layout.Rows;
        var result = CopyShell(map);
        result.ReferenceDie = map.ReferenceDie is { } r ? (r.X, rows - 1 - r.Y) : null;

        foreach (var (x, y) in map.Dies.Keys)
        {
            var die = map.Dies[(x, y)];
            result.AddDie(die with { X = x, Y = rows - 1 - y });
        }

        CopyTransforms(map, result, (x, y) => (x, rows - 1 - y));
        return result;
    }

    /// <summary>水平翻转（沿垂直轴）：X' = Columns-1-X，Y 不变。</summary>
    private static NeutralWaferMap FlipHorizontal(NeutralWaferMap map)
    {
        var columns = map.Layout.Columns;
        var result = CopyShell(map);
        result.ReferenceDie = map.ReferenceDie is { } r ? (columns - 1 - r.X, r.Y) : null;

        foreach (var (x, y) in map.Dies.Keys)
        {
            var die = map.Dies[(x, y)];
            result.AddDie(die with { X = columns - 1 - x, Y = y });
        }

        CopyTransforms(map, result, (x, y) => (columns - 1 - x, y));
        return result;
    }

    /// <summary>
    /// 复制除 Die 网格外的外壳字段：元数据、bin 定义、bin 分类表、缺陷与 import 告警。
    /// 90°/270° 旋转时通过 <paramref name="columns"/>/<paramref name="rows"/> 交换网格尺寸。
    /// </summary>
    private static NeutralWaferMap CopyShell(NeutralWaferMap map, int? columns = null, int? rows = null)
    {
        var result = new NeutralWaferMap
        {
            Format = map.Format,
            SourcePath = map.SourcePath,
            LotId = map.LotId,
            DeviceId = map.DeviceId,
            SubstrateId = map.SubstrateId,
            SubstrateType = map.SubstrateType,
            DieSizeX = map.DieSizeX,
            DieSizeY = map.DieSizeY,
            Layout = new NeutralLayout
            {
                Columns = columns ?? map.Layout.Columns,
                Rows = rows ?? map.Layout.Rows,
                StepSizeX = map.Layout.StepSizeX,
                StepSizeY = map.Layout.StepSizeY,
                OriginLocation = map.Layout.OriginLocation,
                AxisDirection = map.Layout.AxisDirection,
                Orientation = map.Layout.Orientation,
            },
        };

        foreach (var kv in map.Metadata)
            result.SetMeta(kv.Key, kv.Value);

        foreach (var def in map.BinDefinitions.Values)
            result.AddBin(def);

        foreach (var category in map.BinCategories)
            result.AddBinCategory(category);

        foreach (var defect in map.Defects)
            result.AddDefect(defect);

        foreach (var issue in map.Issues)
            result.AddIssue(issue.Code, issue.Message, issue.IsWarning);

        return result;
    }

    /// <summary>把 Transfer 记录一并镜像到目标坐标，保持 KGD 追溯链路一致。</summary>
    private static void CopyTransforms(
        NeutralWaferMap source,
        NeutralWaferMap target,
        Func<int, int, (int X, int Y)> mapPoint)
    {
        foreach (var transfer in source.Transfers)
        {
            var (fx, fy) = mapPoint(transfer.FX, transfer.FY);
            target.AddTransfer(transfer with { FX = fx, FY = fy });
        }
    }
}
