using WaferMap.Import.Model;

namespace WaferMap.Mega;

/// <summary>
/// 中性模型 <see cref="NeutralWaferMap"/> → SINF 配方结构 <see cref="SinfDieInfo"/> 的转换器。
///
/// <para>本转换器是只读、非破坏性的：不改动输入的中性模型，也不改动现有导入/导出模块，
/// 仅作为桥接，把项目内部的中性表示翻译成 Mega 模块约定的 <see cref="SinfDieInfo"/>。
/// 坐标轴、bin 类别与 DieLevel 的映射规则与 <see cref="NeutralToMegaConverter"/> 完全一致。</para>
///
/// <para>字段映射与坐标约定（关键，保证语义一致）：</para>
/// <list type="bullet">
/// <item>坐标轴互换 + 0 基→1 基：中性 <c>NeutralDie(X=列, Y=行, 0 基)</c>
///   译为 <c>SinfDie.Coordinate(X=行, Y=列, 1 基)</c>，即
///   <c>Coordinate.X = Y + 1</c>、<c>Coordinate.Y = X + 1</c>（与 <see cref="NeutralToMegaConverter"/> 一致）。</item>
/// <item>参考 die：中性 (X=列, Y=行, 0 基) → <c>ReferenceDieX = Y + 1</c>（行）、
///   <c>ReferenceDieY = X + 1</c>（列）；缺省时保持 0。</item>
/// <item>bin 类别 → Die 类型：Pass→GoodDie、Fail→DefectDie、Null/Edge→BlankDie、
///   Skip→ForBiddenDie、Reference→ReferenceDie、Marked→OriginalDie、Unknown→ExceptionDie。</item>
/// <item>DieLevel 沿用参考项目的语义化编码：GoodDie=0、BlankDie=-2、ForBiddenDie=-1、
///   其余类别用正数占位。</item>
/// <item>间距：优先布局步距（StepSize），缺失或非法时回退 die 物理尺寸（DieSize），再缺失保持 0。</item>
/// </list>
///
/// <para>中性模型不携带、保留默认值的字段：DATBytes（原始 DAT 二进制）、
/// REFPX2Circle/REFPY2Circle（参考点距圆心物理距离）、RowHead/RowBottom/ColOffset/RowOffset
/// （MegaTXT 文本解析信息）、RegionTypeInfos/MPWDieWidth/MPWDieHeight（MPW 专用）、
/// Version/SinfDieInfoVersion（导入版本）。</para>
/// </summary>
public static class NeutralToSinfDieConverter
{
    /// <summary>把中性 map 转换为 Mega 模块的 <see cref="SinfDieInfo"/>。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> 为 null。</exception>
    public static SinfDieInfo ToSinfDieInfo(NeutralWaferMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var layout = map.Layout ?? new NeutralLayout();
        var result = new SinfDieInfo
        {
            Device = map.DeviceId,
            Lot = map.LotId,
            Wafer = map.SubstrateId,
            FlatPosition = GetMeta(map, "ORGFNLOC", "FNLOC"),
            RowCount = layout.Rows,
            ColCount = layout.Columns,
            BCEQU = GetMeta(map, "BCEQU"),
            DUTMS = GetMeta(map, "DUTMS"),
            XDIES = (float)PickPitch(layout.StepSizeX, map.DieSizeX),
            YDIES = (float)PickPitch(layout.StepSizeY, map.DieSizeY),
            SinfType = NeutralToMegaConverter.MapFormat(map.Format),
            OriginDATName = Path.GetFileName(map.SourcePath),
            ReserveType = MapReserveType.None,
            TotalDice = map.Dies.Count,
            RowDirection = MapRowDirection.无指定,
            ColDirection = MapColDirection.无指定,
            WaferSize = GetMetaInt(map, "WaferSize", "WAFERSIZE"),
        };

        if (map.ReferenceDie is { } reference)
        {
            result.ReferenceDieX = reference.Y + 1;
            result.ReferenceDieY = reference.X + 1;
        }

        foreach (var (x, y) in map.Dies.Keys.OrderBy(k => k.Y).ThenBy(k => k.X))
        {
            var die = map.Dies[(x, y)];
            result.SinfDieList.Add(new SinfDie
            {
                DieCode = die.BinCode,
                DieType = NeutralToMegaConverter.ToDieType(die.Class),
                DieLevel = NeutralToMegaConverter.ToDieLevel(die.Class),
                Coordinate = new MegaPoint(y + 1, x + 1),
            });
        }

        result.OkSelectDieCodes = map.GoodDies
            .Select(d => d.BinCode)
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();

        return result;
    }

    /// <summary>间距取值：优先布局步距（StepSize），缺失时回退 die 物理尺寸（DieSize），均非法时为 0。</summary>
    private static double PickPitch(double stepSize, double dieSize)
    {
        if (stepSize > 0 && double.IsFinite(stepSize))
            return stepSize;
        return dieSize > 0 && double.IsFinite(dieSize) ? dieSize : 0;
    }

    /// <summary>从元数据里按候选键取值（大小写不敏感），取第一个命中的非空值。</summary>
    private static string GetMeta(NeutralWaferMap map, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.Metadata.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;
        }
        return string.Empty;
    }

    /// <summary>从元数据里按候选键取整数值（大小写不敏感），解析失败或缺失时返回 0。</summary>
    private static int GetMetaInt(NeutralWaferMap map, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.Metadata.TryGetValue(key, out var value) &&
                int.TryParse(value, out var parsed))
                return parsed;
        }
        return 0;
    }
}
